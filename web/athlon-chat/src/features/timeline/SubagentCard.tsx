import { memo } from "react";
import { type SubagentEntry } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { t } from "../../utils/i18n";

const VERBS: Record<string, [string, string]> = {
  searching: ["subagentVerbSearching", "Searching"],
  reading: ["subagentVerbReading", "Reading"],
  exploring: ["subagentVerbExploring", "Exploring"],
  running: ["subagentVerbRunning", "Running"],
  writing: ["subagentVerbWriting", "Writing"],
};

function activityLine(entry: SubagentEntry): string {
  if (!entry.activityVerb) return "";
  const mapped = VERBS[entry.activityVerb];
  const verb = mapped ? t(mapped[0], mapped[1]) : entry.activityVerb;
  return entry.activityDetail ? `${verb} ${entry.activityDetail}` : verb;
}

function exploredLine(count: number): string {
  if (count === 1) return t("subagentExploringOne", "Exploring 1 file");
  return t("subagentExploringMany", "Exploring {0} files").replace("{0}", String(count));
}

export const SubagentCard = memo(function SubagentCard({
  entry,
  nested = false,
}: {
  entry: SubagentEntry;
  nested?: boolean;
}) {
  const running = entry.phase === "running";
  const status = activityLine(entry);
  const phaseLine =
    entry.phase === "failed"
      ? t("failed", "Failed")
      : entry.phase === "cancelled"
        ? t("subagentStopped", "Stopped")
        : "";

  const card = (
      <div className="subagent-card" data-tool-call-id={entry.toolCallId}>
        <div className="subagent-card-header">
          <span className="subagent-card-mark" aria-hidden="true" />
          <span className="subagent-card-title" title={entry.title}>
            {entry.title}
          </span>
          {entry.role ? <span className="subagent-card-role">{entry.role}</span> : null}
          {running ? (
            <button
              type="button"
              className="subagent-card-stop"
              onClick={() => postToHost({ type: "stopSubagent", toolCallId: entry.toolCallId })}
            >
              {t("subagentStop", "Stop")}
            </button>
          ) : null}
        </div>
        {status ? <div className="subagent-card-status">{status}</div> : null}
        {entry.exploredFileCount > 0 || running || phaseLine ? (
          <div className="subagent-card-meta">
            {entry.exploredFileCount > 0 ? (
              <div className="subagent-card-meta-line">{exploredLine(entry.exploredFileCount)}</div>
            ) : null}
            {running ? (
              <div className="subagent-card-meta-line is-waiting">
                {t("subagentWaiting", "Waiting for subagent")}
              </div>
            ) : phaseLine ? (
              <div className="subagent-card-meta-line">{phaseLine}</div>
            ) : null}
          </div>
        ) : null}
      </div>
  );

  if (nested) return card;
  return <div className="message-row assistant subagent-row">{card}</div>;
});
