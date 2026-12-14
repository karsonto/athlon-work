import { ipcClient } from "../protocol/ipc";
import { composerStore } from "./composerStore";

export interface ScheduledSendState {
  modalOpen: boolean;
  draftText: string;
  /** Local datetime-local value pieces */
  date: string; // yyyy-MM-dd
  time: string; // HH:mm
  /** Active preset minutes, or null when custom */
  presetMinutes: number | null;
  /** Armed pending send */
  pending: ScheduledSendPending | null;
}

export interface ScheduledSendPending {
  id: string;
  text: string;
  sendAtMs: number;
}

type Listener = () => void;

const PRESETS = [30, 60, 180, 300] as const;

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
    date: formatLocalDate(inOneHour),
    time: formatLocalTime(inOneHour),
    presetMinutes: 60,
    pending: null,
  };
}

class ScheduledSendStore {
  private state: ScheduledSendState = defaultState();
  private listeners = new Set<Listener>();
  private timer: ReturnType<typeof setTimeout> | null = null;

  readonly presets = PRESETS;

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
      date: formatLocalDate(inOneHour),
      time: formatLocalTime(inOneHour),
      presetMinutes: 60,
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

  getSelectedSendAt(): Date | null {
    return combineLocalDateTime(this.state.date, this.state.time);
  }

  /** Confirm schedule: arm timer, clear composer draft, close modal. */
  confirm(): boolean {
    const text = this.state.draftText.trim();
    const at = this.getSelectedSendAt();
    if (!text || !at || at.getTime() <= Date.now() + 5_000) {
      return false;
    }

    this.armPending({
      id: `sched-${Date.now()}`,
      text,
      sendAtMs: at.getTime(),
    });
    this.state = { ...this.state, modalOpen: false };
    composerStore.clearAfterSend();
    void ipcClient.invoke("composer.setText", { text: "" }).catch(() => {});
    this.emit();
    return true;
  }

  sendNow(): void {
    const pending = this.state.pending;
    if (!pending) return;
    this.clearTimer();
    this.state = { ...this.state, pending: null };
    this.emit();
    composerStore.clearAfterSend();
    void ipcClient.invoke("composer.send", { text: pending.text }).catch(() => {});
  }

  cancelPending(): void {
    this.clearTimer();
    this.state = { ...this.state, pending: null };
    this.emit();
  }

  resetForTests(): void {
    this.clearTimer();
    this.state = defaultState();
    this.emit();
  }

  private armPending(pending: ScheduledSendPending): void {
    this.clearTimer();
    this.state = { ...this.state, pending };
    const delay = Math.max(0, pending.sendAtMs - Date.now());
    this.timer = setTimeout(() => {
      this.timer = null;
      const current = this.state.pending;
      if (!current || current.id !== pending.id) return;
      this.state = { ...this.state, pending: null };
      this.emit();
      composerStore.clearAfterSend();
      void ipcClient.invoke("composer.send", { text: current.text }).catch(() => {});
    }, delay);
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
