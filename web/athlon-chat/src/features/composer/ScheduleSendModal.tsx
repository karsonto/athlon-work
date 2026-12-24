import { useEffect, useSyncExternalStore } from "react";
import { Calendar } from "lucide-react";
import { useDraggableDialog } from "../shell/useDraggableDialog";
import {
  formatDisplayTime,
  scheduledSendStore,
} from "./scheduledSendStore";
import type { Weekday } from "./scheduledSendTiming";

const ONCE_PRESET_LABELS: Record<number, string> = {
  30: "30 min",
  60: "1 hour",
  180: "3 hours",
  300: "5 hours",
};

const REPEAT_PRESET_LABELS: Record<number, string> = {
  15: "15 min",
  30: "30 min",
  60: "1 hour",
  120: "2 hours",
};

const WEEKDAY_OPTIONS: { day: Weekday; label: string }[] = [
  { day: 1, label: "Mon" },
  { day: 2, label: "Tue" },
  { day: 3, label: "Wed" },
  { day: 4, label: "Thu" },
  { day: 5, label: "Fri" },
  { day: 6, label: "Sat" },
  { day: 0, label: "Sun" },
];

export function ScheduleSendModal() {
  const state = useSyncExternalStore(
    scheduledSendStore.subscribe,
    scheduledSendStore.getSnapshot,
    scheduledSendStore.getSnapshot
  );

  const sendAt = scheduledSendStore.getSelectedSendAt();
  const canConfirm = scheduledSendStore.canConfirm();

  const { dialogStyle, dragHandleProps } = useDraggableDialog(state.modalOpen);

  useEffect(() => {
    if (!state.modalOpen) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") scheduledSendStore.closeModal();
    };
    const onDismiss = () => scheduledSendStore.closeModal();
    document.addEventListener("keydown", onKeyDown);
    window.addEventListener("athlon:dismiss-overlays", onDismiss);
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      window.removeEventListener("athlon:dismiss-overlays", onDismiss);
    };
  }, [state.modalOpen]);

  if (!state.modalOpen) return null;

  const primaryLabel =
    state.mode === "repeat"
      ? sendAt
        ? `Start · next ${formatDisplayTime(sendAt.getTime())}`
        : "Start repeating"
      : sendAt
        ? `Send at ${formatDisplayTime(sendAt.getTime())}`
        : "Schedule";

  return (
    <div
      className="schedule-send-modal"
      role="dialog"
      aria-modal="true"
      aria-label="Schedule a send"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) scheduledSendStore.closeModal();
      }}
    >
      <div className="schedule-send-dialog" style={dialogStyle}>
        <h2 className="schedule-send-title dialog-drag-handle" {...dragHandleProps}>
          Schedule a send
        </h2>

        <input
          type="text"
          className="schedule-send-text"
          value={state.draftText}
          onChange={(e) => scheduledSendStore.setDraftText(e.target.value)}
          placeholder="Message to send…"
          autoFocus
        />

        <div className="schedule-send-mode" role="group" aria-label="Schedule mode">
          <button
            type="button"
            className={`schedule-send-mode-btn${state.mode === "once" ? " is-selected" : ""}`}
            onClick={() => scheduledSendStore.setMode("once")}
          >
            Once
          </button>
          <button
            type="button"
            className={`schedule-send-mode-btn${state.mode === "repeat" ? " is-selected" : ""}`}
            onClick={() => scheduledSendStore.setMode("repeat")}
          >
            Repeat
          </button>
        </div>

        {state.mode === "once" ? (
          <>
            <div className="schedule-send-datetime-row">
              <label className="schedule-send-date-field">
                <input
                  type="date"
                  value={state.date}
                  onChange={(e) => scheduledSendStore.setDate(e.target.value)}
                />
                <Calendar size={14} aria-hidden />
              </label>
              <input
                type="time"
                className="schedule-send-time"
                value={state.time}
                onChange={(e) => scheduledSendStore.setTime(e.target.value)}
              />
            </div>

            <div className="schedule-send-presets" role="group" aria-label="Quick delays">
              {scheduledSendStore.presets.map((minutes) => (
                <button
                  key={minutes}
                  type="button"
                  className={`schedule-send-preset${
                    state.presetMinutes === minutes ? " is-selected" : ""
                  }`}
                  onClick={() => scheduledSendStore.applyPreset(minutes)}
                >
                  {ONCE_PRESET_LABELS[minutes] ?? `${minutes} min`}
                </button>
              ))}
            </div>
          </>
        ) : (
          <>
            <div className="schedule-send-weekdays" role="group" aria-label="Weekdays">
              {WEEKDAY_OPTIONS.map(({ day, label }) => {
                const selected = state.weekdays.includes(day);
                return (
                  <button
                    key={day}
                    type="button"
                    className={`schedule-send-weekday${selected ? " is-selected" : ""}`}
                    aria-pressed={selected}
                    onClick={() => scheduledSendStore.toggleWeekday(day)}
                  >
                    {label}
                  </button>
                );
              })}
            </div>

            <div className="schedule-send-datetime-row">
              <label className="schedule-send-window-field">
                <span>From</span>
                <input
                  type="time"
                  className="schedule-send-time"
                  value={state.windowStart}
                  onChange={(e) => scheduledSendStore.setWindowStart(e.target.value)}
                />
              </label>
              <label className="schedule-send-window-field">
                <span>To</span>
                <input
                  type="time"
                  className="schedule-send-time"
                  value={state.windowEnd}
                  onChange={(e) => scheduledSendStore.setWindowEnd(e.target.value)}
                />
              </label>
            </div>

            <div className="schedule-send-presets" role="group" aria-label="Interval">
              {scheduledSendStore.repeatIntervalPresets.map((minutes) => (
                <button
                  key={minutes}
                  type="button"
                  className={`schedule-send-preset${
                    state.intervalMinutes === minutes ? " is-selected" : ""
                  }`}
                  onClick={() => scheduledSendStore.setIntervalMinutes(minutes)}
                >
                  {REPEAT_PRESET_LABELS[minutes] ?? `every ${minutes}m`}
                </button>
              ))}
            </div>
          </>
        )}

        <div className="schedule-send-actions">
          <button
            type="button"
            className="schedule-send-btn"
            onClick={() => scheduledSendStore.closeModal()}
          >
            Cancel
          </button>
          <button
            type="button"
            className="schedule-send-btn is-primary"
            disabled={!canConfirm}
            onClick={() => scheduledSendStore.confirm()}
          >
            {primaryLabel}
          </button>
        </div>
      </div>
    </div>
  );
}
