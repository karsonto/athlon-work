import { ipcClient } from "../../protocol/ipc";
import { composerStore } from "./composerStore";
import {
  computeNextSendAt,
  DEFAULT_INTERVAL_MINUTES,
  DEFAULT_REPEAT_WEEKDAYS,
  DEFAULT_WINDOW_END,
  DEFAULT_WINDOW_START,
  formatRepeatSummary,
  isValidWindow,
  normalizeWeekdays,
  REPEAT_INTERVAL_PRESETS,
  type RepeatSchedule,
  type Weekday,
} from "./scheduledSendTiming";

export type ScheduleSendMode = "once" | "repeat";

export interface ScheduledSendState {
  modalOpen: boolean;
  draftText: string;
  mode: ScheduleSendMode;
  /** Local datetime-local value pieces (once mode) */
  date: string; // yyyy-MM-dd
  time: string; // HH:mm
  /** Active once-preset minutes, or null when custom */
  presetMinutes: number | null;
  /** Repeat draft fields */
  intervalMinutes: number;
  weekdays: Weekday[];
  windowStart: string;
  windowEnd: string;
  /** Armed pending send */
  pending: ScheduledSendPending | null;
}

export interface ScheduledSendPendingOnce {
  kind: "once";
  id: string;
  text: string;
  sendAtMs: number;
}

export interface ScheduledSendPendingRepeat extends RepeatSchedule {
  kind: "repeat";
  id: string;
  text: string;
  sendAtMs: number;
}

export type ScheduledSendPending = ScheduledSendPendingOnce | ScheduledSendPendingRepeat;

type Listener = () => void;

const ONCE_PRESETS = [30, 60, 180, 300] as const;
const STORAGE_KEY = "athlon.scheduledSend.pending.v1";

function pad2(n: number): string {
  return String(n).padStart(2, "0");
}

export function formatLocalDate(d: Date): string {
  return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
}

export function formatLocalTime(d: Date): string {
  return `${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
}

export function formatDisplayTime(ms: number): string {
  const d = new Date(ms);
  return formatLocalTime(d);
}

export function formatDisplayDate(ms: number): string {
  return formatLocalDate(new Date(ms));
}

function combineLocalDateTime(date: string, time: string): Date | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date) || !/^\d{2}:\d{2}$/.test(time)) {
    return null;
  }
  const [y, m, day] = date.split("-").map(Number);
  const [hh, mm] = time.split(":").map(Number);
  const d = new Date(y!, m! - 1, day!, hh!, mm!, 0, 0);
  return Number.isNaN(d.getTime()) ? null : d;
}

function defaultState(): ScheduledSendState {
  const inOneHour = new Date(Date.now() + 60 * 60 * 1000);
  return {
    modalOpen: false,
    draftText: "",
    mode: "once",
    date: formatLocalDate(inOneHour),
    time: formatLocalTime(inOneHour),
    presetMinutes: 60,
    intervalMinutes: DEFAULT_INTERVAL_MINUTES,
    weekdays: [...DEFAULT_REPEAT_WEEKDAYS],
    windowStart: DEFAULT_WINDOW_START,
    windowEnd: DEFAULT_WINDOW_END,
    pending: null,
  };
}

function parseStoredPending(raw: string | null): ScheduledSendPending | null {
  if (!raw) return null;
  try {
    const data = JSON.parse(raw) as Partial<ScheduledSendPending> & {
      kind?: string;
      sendAtMs?: number;
      text?: string;
      id?: string;
    };
    if (!data || typeof data.text !== "string" || !data.text.trim()) return null;
    if (typeof data.id !== "string" || !data.id) return null;
    if (typeof data.sendAtMs !== "number" || !Number.isFinite(data.sendAtMs)) return null;

    if (data.kind === "repeat") {
      const intervalMinutes = Math.floor(Number((data as ScheduledSendPendingRepeat).intervalMinutes));
      const weekdays = normalizeWeekdays((data as ScheduledSendPendingRepeat).weekdays ?? []);
      const windowStart = String((data as ScheduledSendPendingRepeat).windowStart ?? "");
      const windowEnd = String((data as ScheduledSendPendingRepeat).windowEnd ?? "");
      if (intervalMinutes < 1 || weekdays.length === 0 || !isValidWindow(windowStart, windowEnd)) {
        return null;
      }
      return {
        kind: "repeat",
        id: data.id,
        text: data.text.trim(),
        sendAtMs: data.sendAtMs,
        intervalMinutes,
        weekdays,
        windowStart,
        windowEnd,
      };
    }

    // Legacy / once
    return {
      kind: "once",
      id: data.id,
      text: data.text.trim(),
      sendAtMs: data.sendAtMs,
    };
  } catch {
    return null;
  }
}

class ScheduledSendStore {
  private state: ScheduledSendState = defaultState();
  private listeners = new Set<Listener>();
  private timer: ReturnType<typeof setTimeout> | null = null;
  private hydrated = false;

  readonly presets = ONCE_PRESETS;
  readonly repeatIntervalPresets = REPEAT_INTERVAL_PRESETS;

  constructor() {
    this.hydrateFromStorage();
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = (): ScheduledSendState => this.state;

  openModal(seedText?: string): void {
    const text = (seedText ?? composerStore.getSnapshot().composerText).trim() || "Continue.";
    const inOneHour = new Date(Date.now() + 60 * 60 * 1000);
    this.state = {
      ...this.state,
      modalOpen: true,
      draftText: text,
      mode: "once",
      date: formatLocalDate(inOneHour),
      time: formatLocalTime(inOneHour),
      presetMinutes: 60,
      intervalMinutes: DEFAULT_INTERVAL_MINUTES,
      weekdays: [...DEFAULT_REPEAT_WEEKDAYS],
      windowStart: DEFAULT_WINDOW_START,
      windowEnd: DEFAULT_WINDOW_END,
    };
    this.emit();
  }

  closeModal(): void {
    this.state = { ...this.state, modalOpen: false };
    this.emit();
  }

  setDraftText(text: string): void {
    this.state = { ...this.state, draftText: text };
    this.emit();
  }

  setMode(mode: ScheduleSendMode): void {
    this.state = { ...this.state, mode };
    this.emit();
  }

  setDate(date: string): void {
    this.state = { ...this.state, date, presetMinutes: null };
    this.emit();
  }

  setTime(time: string): void {
    this.state = { ...this.state, time, presetMinutes: null };
    this.emit();
  }

  applyPreset(minutes: number): void {
    const at = new Date(Date.now() + minutes * 60 * 1000);
    this.state = {
      ...this.state,
      date: formatLocalDate(at),
      time: formatLocalTime(at),
      presetMinutes: minutes,
    };
    this.emit();
  }

  setIntervalMinutes(minutes: number): void {
    const n = Math.floor(minutes);
    if (!Number.isFinite(n) || n < 1) return;
    this.state = { ...this.state, intervalMinutes: n };
    this.emit();
  }

  toggleWeekday(day: Weekday): void {
    const set = new Set(this.state.weekdays);
    if (set.has(day)) {
      set.delete(day);
    } else {
      set.add(day);
    }
    this.state = { ...this.state, weekdays: normalizeWeekdays([...set]) };
    this.emit();
  }

  setWindowStart(windowStart: string): void {
    this.state = { ...this.state, windowStart };
    this.emit();
  }

  setWindowEnd(windowEnd: string): void {
    this.state = { ...this.state, windowEnd };
    this.emit();
  }

  getSelectedSendAt(): Date | null {
    if (this.state.mode === "repeat") {
      return computeNextSendAt({
        now: new Date(),
        intervalMinutes: this.state.intervalMinutes,
        weekdays: this.state.weekdays,
        windowStart: this.state.windowStart,
        windowEnd: this.state.windowEnd,
      });
    }
    return combineLocalDateTime(this.state.date, this.state.time);
  }

  canConfirm(): boolean {
    const text = this.state.draftText.trim();
    if (!text) return false;
    if (this.state.mode === "once") {
      const at = this.getSelectedSendAt();
      return at != null && at.getTime() > Date.now() + 5_000;
    }
    if (this.state.intervalMinutes < 1) return false;
    if (this.state.weekdays.length === 0) return false;
    if (!isValidWindow(this.state.windowStart, this.state.windowEnd)) return false;
    return this.getSelectedSendAt() != null;
  }

  /** Confirm schedule: arm timer, clear composer draft, close modal. */
  confirm(): boolean {
    if (!this.canConfirm()) return false;
    const text = this.state.draftText.trim();

    if (this.state.mode === "once") {
      const at = this.getSelectedSendAt();
      if (!at) return false;
      this.armPending({
        kind: "once",
        id: `sched-${Date.now()}`,
        text,
        sendAtMs: at.getTime(),
      });
    } else {
      const next = this.getSelectedSendAt();
      if (!next) return false;
      this.armPending({
        kind: "repeat",
        id: `sched-${Date.now()}`,
        text,
        sendAtMs: next.getTime(),
        intervalMinutes: this.state.intervalMinutes,
        weekdays: [...this.state.weekdays],
        windowStart: this.state.windowStart,
        windowEnd: this.state.windowEnd,
      });
    }

    this.state = { ...this.state, modalOpen: false };
    composerStore.clearAfterSend();
    void ipcClient.invoke("composer.setText", { text: "" }).catch(() => {});
    this.emit();
    return true;
  }

  sendNow(): void {
    const pending = this.state.pending;
    if (!pending) return;

    this.dispatchSend(pending.text);

    if (pending.kind === "once") {
      this.clearTimer();
      this.state = { ...this.state, pending: null };
      this.persistPending(null);
      this.emit();
      return;
    }

    const next = computeNextSendAt({
      now: new Date(),
      intervalMinutes: pending.intervalMinutes,
      weekdays: pending.weekdays,
      windowStart: pending.windowStart,
      windowEnd: pending.windowEnd,
    });
    if (!next) {
      this.clearTimer();
      this.state = { ...this.state, pending: null };
      this.persistPending(null);
      this.emit();
      return;
    }

    this.armPending({ ...pending, sendAtMs: next.getTime() });
    this.emit();
  }

  cancelPending(): void {
    this.clearTimer();
    this.state = { ...this.state, pending: null };
    this.persistPending(null);
    this.emit();
  }

  getRepeatSummary(pending: ScheduledSendPendingRepeat): string {
    return formatRepeatSummary(pending);
  }

  resetForTests(): void {
    this.clearTimer();
    this.persistPending(null);
    this.state = defaultState();
    this.hydrated = true;
    this.emit();
  }

  private hydrateFromStorage(): void {
    if (this.hydrated) return;
    this.hydrated = true;
    if (typeof localStorage === "undefined") return;
    const pending = parseStoredPending(localStorage.getItem(STORAGE_KEY));
    if (!pending) return;

    if (pending.kind === "once") {
      if (pending.sendAtMs <= Date.now()) {
        // Missed one-shot: drop silently (don't surprise-send on load).
        this.persistPending(null);
        return;
      }
      this.armPending(pending);
      return;
    }

    // Recompute next slot from now so stale next times don't fire late bursts.
    const next = computeNextSendAt({
      now: new Date(),
      intervalMinutes: pending.intervalMinutes,
      weekdays: pending.weekdays,
      windowStart: pending.windowStart,
      windowEnd: pending.windowEnd,
    });
    if (!next) {
      this.persistPending(null);
      return;
    }
    this.armPending({ ...pending, sendAtMs: next.getTime() });
  }

  private armPending(pending: ScheduledSendPending): void {
    this.clearTimer();
    this.state = { ...this.state, pending };
    this.persistPending(pending);
    const delay = Math.max(0, pending.sendAtMs - Date.now());
    this.timer = setTimeout(() => {
      this.timer = null;
      const current = this.state.pending;
      if (!current || current.id !== pending.id) return;

      this.dispatchSend(current.text);

      if (current.kind === "once") {
        this.state = { ...this.state, pending: null };
        this.persistPending(null);
        this.emit();
        return;
      }

      const next = computeNextSendAt({
        now: new Date(),
        intervalMinutes: current.intervalMinutes,
        weekdays: current.weekdays,
        windowStart: current.windowStart,
        windowEnd: current.windowEnd,
      });
      if (!next) {
        this.state = { ...this.state, pending: null };
        this.persistPending(null);
        this.emit();
        return;
      }

      this.armPending({ ...current, sendAtMs: next.getTime() });
      this.emit();
    }, delay);
  }

  private dispatchSend(text: string): void {
    composerStore.clearAfterSend();
    void ipcClient.invoke("composer.send", { text }).catch(() => {});
  }

  private persistPending(pending: ScheduledSendPending | null): void {
    if (typeof localStorage === "undefined") return;
    try {
      if (!pending) {
        localStorage.removeItem(STORAGE_KEY);
      } else {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(pending));
      }
    } catch {
      // ignore quota / private mode
    }
  }

  private clearTimer(): void {
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = null;
    }
  }

  private emit(): void {
    this.listeners.forEach((l) => l());
  }
}

export const scheduledSendStore = new ScheduledSendStore();
export { ScheduledSendStore };
