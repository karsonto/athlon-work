/** JS getDay(): 0=Sun … 6=Sat */

export type Weekday = 0 | 1 | 2 | 3 | 4 | 5 | 6;

export interface RepeatSchedule {
  intervalMinutes: number;
  /** Selected weekdays (JS getDay). */
  weekdays: Weekday[];
  /** HH:mm inclusive window start */
  windowStart: string;
  /** HH:mm exclusive window end */
  windowEnd: string;
}

export interface ComputeNextSendAtInput extends RepeatSchedule {
  now: Date;
}

const TIME_RE = /^([01]\d|2[0-3]):([0-5]\d)$/;

export function parseHm(value: string): { hours: number; minutes: number } | null {
  const m = TIME_RE.exec(value.trim());
  if (!m) return null;
  return { hours: Number(m[1]), minutes: Number(m[2]) };
}

export function isValidWindow(windowStart: string, windowEnd: string): boolean {
  const start = parseHm(windowStart);
  const end = parseHm(windowEnd);
  if (!start || !end) return false;
  const startMin = start.hours * 60 + start.minutes;
  const endMin = end.hours * 60 + end.minutes;
  return startMin < endMin;
}

export function normalizeWeekdays(weekdays: readonly number[]): Weekday[] {
  const set = new Set<Weekday>();
  for (const d of weekdays) {
    if (Number.isInteger(d) && d >= 0 && d <= 6) {
      set.add(d as Weekday);
    }
  }
  return [...set].sort((a, b) => a - b);
}

function atLocalMinutes(day: Date, minutes: number): Date {
  const next = new Date(day.getFullYear(), day.getMonth(), day.getDate(), 0, 0, 0, 0);
  next.setMinutes(minutes);
  return next;
}

/**
 * Next local send time for a repeat schedule.
 * Window is [windowStart, windowEnd). Fires at windowStart, then every intervalMinutes
 * while the fire time is still strictly before windowEnd.
 */
export function computeNextSendAt(input: ComputeNextSendAtInput): Date | null {
  const interval = Math.floor(input.intervalMinutes);
  if (interval < 1) return null;

  const weekdays = normalizeWeekdays(input.weekdays);
  if (weekdays.length === 0) return null;

  const start = parseHm(input.windowStart);
  const end = parseHm(input.windowEnd);
  if (!start || !end) return null;

  const startMin = start.hours * 60 + start.minutes;
  const endMin = end.hours * 60 + end.minutes;
  if (startMin >= endMin) return null;

  const weekdaySet = new Set(weekdays);
  const now = new Date(input.now.getTime());
  // Search up to 14 days so we always find the next selected weekday.
  for (let dayOffset = 0; dayOffset < 14; dayOffset++) {
    const day = new Date(now.getFullYear(), now.getMonth(), now.getDate() + dayOffset);
    if (!weekdaySet.has(day.getDay() as Weekday)) {
      continue;
    }

    const candidates: number[] = [];
    for (let m = startMin; m < endMin; m += interval) {
      candidates.push(m);
    }
    if (candidates.length === 0) {
      continue;
    }

    for (const m of candidates) {
      const at = atLocalMinutes(day, m);
      if (at.getTime() <= now.getTime()) {
        continue;
      }
      return at;
    }
  }

  return null;
}

const WEEKDAY_SHORT = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"] as const;

/** Compact summary like `Mon–Fri 09:00–18:00 · every 60m`. */
export function formatRepeatSummary(schedule: RepeatSchedule): string {
  const days = normalizeWeekdays(schedule.weekdays);
  const dayLabel = formatWeekdayRange(days);
  return `${dayLabel} ${schedule.windowStart}–${schedule.windowEnd} · every ${schedule.intervalMinutes}m`;
}

function formatWeekdayRange(days: Weekday[]): string {
  if (days.length === 0) return "—";
  if (days.length === 7) return "Every day";

  // Contiguous Mon–Fri etc.
  const isContiguous =
    days.length > 1 && days.every((d, i) => i === 0 || d === days[i - 1]! + 1);
  if (isContiguous) {
    return `${WEEKDAY_SHORT[days[0]!]}–${WEEKDAY_SHORT[days[days.length - 1]!]}`;
  }

  return days.map((d) => WEEKDAY_SHORT[d]).join(",");
}

export const DEFAULT_REPEAT_WEEKDAYS: Weekday[] = [1, 2, 3, 4, 5];
export const DEFAULT_WINDOW_START = "09:00";
export const DEFAULT_WINDOW_END = "18:00";
export const DEFAULT_INTERVAL_MINUTES = 60;
export const REPEAT_INTERVAL_PRESETS = [15, 30, 60, 120] as const;
