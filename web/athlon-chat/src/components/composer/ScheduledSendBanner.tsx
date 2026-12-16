import { useSyncExternalStore } from "react";
import { Clock, X } from "lucide-react";
import {
  formatDisplayTime,
  scheduledSendStore,
} from "../../state/scheduledSendStore";

function truncate(text: string, max = 48): string {
  const t = text.replace(/\s+/g, " ").trim();
  if (t.length <= max) return t;
  return `${t.slice(0, max - 1)}…`;
}

export function ScheduledSendBanner() {
  const state = useSyncExternalStore(
    scheduledSendStore.subscribe,
    scheduledSendStore.getSnapshot,
    scheduledSendStore.getSnapshot
  );

  if (!state.pending) return null;

  const pending = state.pending;
  const nextLabel = formatDisplayTime(pending.sendAtMs);
  const label =
    pending.kind === "repeat"
      ? `Repeats '${truncate(pending.text, 28)}' · next ${nextLabel} · ${scheduledSendStore.getRepeatSummary(pending)}`
      : `Sends '${truncate(pending.text)}' at ${nextLabel}`;

  return (
    <div className="scheduled-send-banner" role="status">
      <Clock size={14} className="scheduled-send-banner-icon" aria-hidden />
      <span className="scheduled-send-banner-text" title={pending.text}>
        {label}
      </span>
      <button
        type="button"
        className="scheduled-send-now-btn"
        onClick={() => scheduledSendStore.sendNow()}
      >
        Send now
      </button>
      <button
        type="button"
        className="scheduled-send-cancel-btn"
        aria-label="Cancel scheduled send"
        title="Cancel"
        onClick={() => scheduledSendStore.cancelPending()}
      >
        <X size={14} />
      </button>
    </div>
  );
}
