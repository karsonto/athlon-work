import { describe, expect, it } from "vitest";
import {
  computeNextSendAt,
  formatRepeatSummary,
  isValidWindow,
  normalizeWeekdays,
} from "../features/composer/scheduledSendTiming";

describe("scheduledSendTiming", () => {
  it("isValidWindow requires start < end same-day", () => {
    expect(isValidWindow("09:00", "18:00")).toBe(true);
    expect(isValidWindow("09:00", "09:00")).toBe(false);
    expect(isValidWindow("18:00", "09:00")).toBe(false);
    expect(isValidWindow("9:00", "18:00")).toBe(false);
  });

  it("normalizeWeekdays dedupes and sorts", () => {
    expect(normalizeWeekdays([5, 1, 1, 3, 9, -1])).toEqual([1, 3, 5]);
  });

  it("inside window returns next interval slot", () => {
    // Monday 2026-12-14 10:05 → next 10:30 with 30m interval from 09:00
    const now = new Date(2026, 11, 14, 10, 5, 0, 0);
    const next = computeNextSendAt({
      now,
      intervalMinutes: 30,
      weekdays: [1, 2, 3, 4, 5],
      windowStart: "09:00",
      windowEnd: "18:00",
    });
    expect(next).toEqual(new Date(2026, 11, 14, 10, 30, 0, 0));
  });

  it("after a slot time advances to the following slot", () => {
    const now = new Date(2026, 11, 14, 10, 30, 0, 0);
    const next = computeNextSendAt({
      now,
      intervalMinutes: 30,
      weekdays: [1],
      windowStart: "09:00",
      windowEnd: "18:00",
    });
    expect(next).toEqual(new Date(2026, 11, 14, 11, 0, 0, 0));
  });

  it("outside window jumps to next selected day's window start", () => {
    // Monday 19:00 → Tuesday 09:00
    const now = new Date(2026, 11, 14, 19, 0, 0, 0);
    const next = computeNextSendAt({
      now,
      intervalMinutes: 60,
      weekdays: [1, 2, 3, 4, 5],
      windowStart: "09:00",
      windowEnd: "18:00",
    });
    expect(next).toEqual(new Date(2026, 11, 15, 9, 0, 0, 0));
  });

  it("weekend jumps to Monday window start", () => {
    // Saturday 2026-12-12 → Monday 09:00
    const now = new Date(2026, 11, 12, 12, 0, 0, 0);
    const next = computeNextSendAt({
      now,
      intervalMinutes: 60,
      weekdays: [1, 2, 3, 4, 5],
      windowStart: "09:00",
      windowEnd: "18:00",
    });
    expect(next).toEqual(new Date(2026, 11, 14, 9, 0, 0, 0));
  });

  it("interval longer than remaining window uses next day start", () => {
    // Monday 17:45, interval 60 from 09:00 → last slot 17:00 already past → Tue 09:00
    const now = new Date(2026, 11, 14, 17, 45, 0, 0);
    const next = computeNextSendAt({
      now,
      intervalMinutes: 60,
      weekdays: [1, 2, 3, 4, 5],
      windowStart: "09:00",
      windowEnd: "18:00",
    });
    expect(next).toEqual(new Date(2026, 11, 15, 9, 0, 0, 0));
  });

  it("returns null when no weekdays selected", () => {
    expect(
      computeNextSendAt({
        now: new Date(2026, 11, 14, 10, 0, 0, 0),
        intervalMinutes: 30,
        weekdays: [],
        windowStart: "09:00",
        windowEnd: "18:00",
      })
    ).toBeNull();
  });

  it("formatRepeatSummary collapses Mon–Fri", () => {
    expect(
      formatRepeatSummary({
        intervalMinutes: 60,
        weekdays: [1, 2, 3, 4, 5],
        windowStart: "09:00",
        windowEnd: "18:00",
      })
    ).toBe("Mon–Fri 09:00–18:00 · every 60m");
  });
});
