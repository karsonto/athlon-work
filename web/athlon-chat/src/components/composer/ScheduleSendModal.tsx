import { useSyncExternalStore } from "react";
import { Calendar } from "lucide-react";
import { useDraggableDialog } from "../../hooks/useDraggableDialog";
import {
  formatDisplayTime,
  scheduledSendStore,
} from "../../state/scheduledSendStore";

const PRESET_LABELS: Record<number, string> = {
  30: "30 min",
  60: "1 hour",
  180: "3 hours",
  300: "5 hours",
};

export function ScheduleSendModal() {
  const state = useSyncExternalStore(
    scheduledSendStore.subscribe,
    scheduledSendStore.getSnapshot,
    scheduledSendStore.getSnapshot
  );

  const sendAt = scheduledSendStore.getSelectedSendAt();
  const canConfirm =
    state.draftText.trim().length > 0 &&
    sendAt != null &&
    sendAt.getTime() > Date.now() + 5_000;

  const { dialogStyle, dragHandleProps } = useDraggableDialog(state.modalOpen);

  if (!state.modalOpen) return null;

  const primaryLabel = sendAt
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
              {PRESET_LABELS[minutes] ?? `${minutes} min`}
            </button>
          ))}
        </div>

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
