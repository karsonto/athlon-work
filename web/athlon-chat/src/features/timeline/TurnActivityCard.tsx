import { memo, useEffect, useMemo, useRef, useState } from "react";
import { Brain, ChevronDown, ChevronsDownUp, ChevronsUpDown, Wrench } from "lucide-react";
import { type SubagentEntry, type TurnActivityEntry, type TurnActivityItem } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { formatThoughtWithDuration, formatWorkedFor, t } from "../../utils/i18n";
import { ThinkingOrbIcon } from "./icons/ThinkingOrbIcon";
import { DiffLinesView } from "./DiffLinesView";
import { FileWriteStreamView, countContentLines } from "./FileWriteStreamView";
import { SubagentCard } from "./SubagentCard";
import { useAutoExpandRunningTools } from "./useAutoExpandRunningTools";

function getItemKey(item: TurnActivityItem, idx: number): string {
  return item.toolCallId || item.messageId || `${item.kind}-${idx}`;
}

function isRunningSubagent(item: TurnActivityItem): boolean {
  return (
    item.kind === "subagent" &&
    (item.phase === "running" || item.status === "running" || item.status === "preparing")
  );
}

function subagentEntryFromItem(item: TurnActivityItem): SubagentEntry {
  const phase =
    item.phase ||
    (item.status === "failed" || item.status === "approval_denied"
      ? "failed"
      : item.status === "cancelled"
        ? "cancelled"
        : item.status === "running" || item.status === "preparing"
          ? "running"
          : "succeeded");
  return {
    kind: "subagent",
    key: `subagent:${item.toolCallId || item.detail || "card"}`,
    seq: 0,
    toolCallId: item.toolCallId || "",
    title: item.subagentTitle || item.detail || "Subagent",
    role: item.subagentRole || item.verb || "",
    activityVerb: item.activityVerb,
    activityDetail: item.activityDetail,
    exploredFileCount: item.exploredFileCount ?? 0,
    phase,
  };
}

function isItemExpandable(item: TurnActivityItem): boolean {
  if (item.kind === "thought" || item.kind === "subagent") return false;
  return Boolean(
    (item.lines && item.lines.length > 0) ||
      item.kind === "command" ||
      item.kind === "edited" ||
      item.body ||
      item.messageId ||
      item.toolCallId
  );
}

function isCommandRunning(item: TurnActivityItem): boolean {
  return item.kind === "command" && (item.status === "running" || item.status === "preparing");
}

function isFileWriteStreaming(item: TurnActivityItem): boolean {
  return (
    item.kind === "edited" &&
    (item.status === "running" || item.status === "preparing") &&
    Boolean(item.body)
  );
}

function isFileWriteItem(item: TurnActivityItem): boolean {
  return item.kind === "edited" && Boolean(item.body);
}

function countTools(entry: TurnActivityEntry): number {
  let toolCount = 0;
  for (const item of entry.items) {
    if (item && item.kind !== "thought") toolCount++;
  }
  if (toolCount === 0) {
    toolCount =
      entry.exploredFileCount +
      entry.searchCount +
      entry.commandCount +
      entry.editedFileCount;
  }
  return toolCount;
}

function getSummaryText(entry: TurnActivityEntry): string {
  const toolCount = countTools(entry);
  if (toolCount === 1) return t("toolsUsedOne", "1 tool used");
  if (toolCount > 1) return t("toolsUsedMany", "{0} tools used").replace("{0}", String(toolCount));
  if (entry.thoughtCount === 1) return t("thoughtsOne", "Thought");
  if (entry.thoughtCount > 1) {
    return t("thoughtsMany", "{0} thoughts").replace("{0}", String(entry.thoughtCount));
  }
  return t("thinking", "Working…");
}

/** Pure model-thinking phase: no tools yet, waiting on the model. */
function isThinkingPhase(entry: TurnActivityEntry): boolean {
  if (countTools(entry) > 0) return false;
  if (entry.items.some((item) => item.status === "running" || item.status === "preparing")) {
    return true;
  }
  // Early placeholder / thoughts not finalized into a countable summary yet.
  return entry.thoughtCount === 0;
}

/** Sealed/live turn that only contains model thoughts (no tools). */
function isThoughtOnly(entry: TurnActivityEntry): boolean {
  if (countTools(entry) > 0) return false;
  return (
    entry.thoughtCount > 0 || entry.items.some((item) => item.kind === "thought" && Boolean(item.body))
  );
}

function hasRunningActivity(entry: TurnActivityEntry): boolean {
  return entry.items.some(
    (item) => item.status === "running" || item.status === "preparing" || isRunningSubagent(item)
  );
}

/** Live wall-clock ms while the fold is still open; frozen host value once sealed. */
function useLiveDurationMs(entry: TurnActivityEntry, isLive: boolean): number {
  const startedAtRef = useRef<number | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());

  useEffect(() => {
    if (!isLive) {
      startedAtRef.current = null;
      return;
    }
    const hostBasedStart = Date.now() - Math.max(0, entry.durationMs);
    if (startedAtRef.current == null) {
      startedAtRef.current = hostBasedStart;
      return;
    }
    const localElapsed = Date.now() - startedAtRef.current;
    // Host duration can jump ahead between tool events — resync if it leads.
    if (entry.durationMs > localElapsed + 500) {
      startedAtRef.current = hostBasedStart;
    }
  }, [isLive, entry.durationMs, entry.key]);

  useEffect(() => {
    if (!isLive) return;
    setNowMs(Date.now());
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [isLive, entry.key]);

  if (!isLive) return entry.durationMs;
  const startedAt = startedAtRef.current ?? Date.now() - Math.max(0, entry.durationMs);
  return Math.max(entry.durationMs, nowMs - startedAt);
}

function mapStatusClass(status?: string | null): string {
  if (!status || status === "succeeded") return "";
  if (status === "failed" || status === "approval_denied" || status === "cancelled") {
    return "failed";
  }
  return "running";
}

const ActivityStepItem = memo(function ActivityStepItem({
  item,
  open,
  onToggle,
}: {
  item: TurnActivityItem;
  open: boolean;
  onToggle: () => void;
}) {
  const outputRef = useRef<HTMLPreElement>(null);

  useEffect(() => {
    if (open && item.kind === "command" && outputRef.current) {
      outputRef.current.scrollTop = outputRef.current.scrollHeight;
    }
  }, [open, item.body, item.kind]);

  if (item.kind === "subagent") {
    return (
      <div className="turn-activity-item is-subagent" data-tool-call-id={item.toolCallId || undefined}>
        <SubagentCard entry={subagentEntryFromItem(item)} nested />
      </div>
    );
  }

  if (item.kind === "thought") {
    return (
      <div className="turn-activity-item has-thought">
        <div className="turn-activity-thought">{item.body || ""}</div>
      </div>
    );
  }

  const hasDiff = Boolean(item.lines && item.lines.length > 0);
  const isCommand = item.kind === "command";
  const isWrite = isFileWriteItem(item);
  const writeStreaming = isFileWriteStreaming(item);
  const writeLines = isWrite ? countContentLines(item.body) : 0;
  const expandable = isItemExpandable(item);
  const statusClass = mapStatusClass(item.status);
  const detailText = item.detail || item.path || "";
  // Match Cursor: streaming/available file body uses "Wrote" (host may send Edited/Writing/编辑).
  const verbText = isWrite ? t("wrote", "Wrote") : item.verb;

  return (
    <div
      className={`turn-activity-item${hasDiff ? " has-diff" : ""}${
        isCommand ? " is-command" : ""
      }${isWrite ? " is-file-write" : ""}${expandable ? " is-expandable" : ""}${
        open ? " open" : ""
      }`}
      data-tool-call-id={item.toolCallId || undefined}
    >
      <button
        type="button"
        className="turn-activity-row"
        title={item.command || item.path || item.detail || ""}
        onClick={() => {
          if (expandable) onToggle();
        }}
      >
        {statusClass ? <span className={`turn-activity-dot ${statusClass}`} /> : null}
        <span className="turn-activity-line">
          {verbText ? <span className="turn-activity-verb">{verbText}</span> : null}
          {detailText ? <span className="turn-activity-detail">{detailText}</span> : null}
        </span>
        {writeLines > 0 ? (
          <span className="turn-activity-item-counts">
            <span className="turn-activity-add">+{writeLines}</span>
          </span>
        ) : null}
        {statusClass && item.statusLabel ? (
          <span className={`tool-status ${statusClass} turn-activity-status`}>
            {item.statusLabel}
          </span>
        ) : null}
        {expandable ? (
          <ChevronDown size={13} className="turn-activity-item-chevron" aria-hidden="true" />
        ) : null}
      </button>

      {open && hasDiff ? (
        <div className="turn-activity-diff">
          <DiffLinesView lines={item.lines} />
        </div>
      ) : null}

      {open && !hasDiff && isWrite ? (
        <FileWriteStreamView content={item.body || ""} streaming={writeStreaming} />
      ) : null}

      {open && !hasDiff && !isWrite && isCommand ? (
        <div className="turn-activity-cmd-card">
          {item.command ? (
            <div className="turn-activity-cmd-header">
              <span className="turn-activity-cmd-prompt">$</span>
              <span className="turn-activity-cmd-text">{item.command}</span>
            </div>
          ) : null}
          {item.body ? (
            <pre ref={outputRef} className="turn-activity-tool-detail turn-activity-cmd-output">
              {item.body}
            </pre>
          ) : null}
        </div>
      ) : null}

      {open && !hasDiff && !isWrite && !isCommand && expandable ? (
        <pre className="turn-activity-tool-detail">{item.body || "…"}</pre>
      ) : null}
    </div>
  );
});

export const TurnActivityCard = memo(function TurnActivityCard({
  entry,
  turnExpand,
  onToggleTurnExpand,
}: {
  entry: TurnActivityEntry;
  turnExpand?: { generation: number; expand: boolean };
  onToggleTurnExpand?: (expand: boolean) => void;
}) {
  // Settings-driven default for live output (composer Settings → 界面).
  // Read once per mount: a change applies on the next session switch / chat reload.
  const expandRunning = useAutoExpandRunningTools();

  const hasLiveStreamOutput = entry.items.some(
    (item) =>
      (isCommandRunning(item) && Boolean(item.body)) ||
      isFileWriteStreaming(item) ||
      isRunningSubagent(item)
  );

  const initialOpenKeys = useMemo(() => {
    const keys: Record<string, boolean> = {};
    if (!expandRunning) return keys;
    entry.items.forEach((item, idx) => {
      if ((isCommandRunning(item) && item.body) || isFileWriteStreaming(item)) {
        keys[getItemKey(item, idx)] = true;
      }
    });
    return keys;
  }, [entry.items, expandRunning]);

  const [foldOpen, setFoldOpen] = useState(hasLiveStreamOutput && expandRunning);
  const [openKeys, setOpenKeys] = useState<Record<string, boolean>>(initialOpenKeys);
  const requestedDetailRef = useRef<Set<string>>(new Set());
  // Live stream patches rewrite entry.items often; without this flag the auto-open effect
  // would undo an explicit Collapse all / summary fold on every output delta.
  const userCollapsedRef = useRef(false);
  const lastTurnExpandGenRef = useRef(0);

  const requestLazyDetail = (item: TurnActivityItem, key: string) => {
    if (item.body || requestedDetailRef.current.has(key)) return;
    if (!item.messageId && !item.toolCallId) return;
    requestedDetailRef.current.add(key);
    postToHost({
      type: "requestToolDetail",
      messageId: item.messageId || undefined,
      toolCallId: item.toolCallId || undefined,
    });
  };

  const applyExpandState = (expand: boolean) => {
    userCollapsedRef.current = !expand;
    setFoldOpen(expand);
    const next: Record<string, boolean> = {};
    entry.items.forEach((item, idx) => {
      if (!isItemExpandable(item)) return;
      const key = getItemKey(item, idx);
      next[key] = expand;
      if (expand) requestLazyDetail(item, key);
    });
    setOpenKeys(next);
  };

  useEffect(() => {
    if (!turnExpand || turnExpand.generation === lastTurnExpandGenRef.current) {
      return;
    }
    lastTurnExpandGenRef.current = turnExpand.generation;
    applyExpandState(turnExpand.expand);
    // entry.items intentionally omitted: turn expand command is authoritative for this gen.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [turnExpand?.generation, turnExpand?.expand]);

  useEffect(() => {
    if (!hasLiveStreamOutput || userCollapsedRef.current || !expandRunning) {
      return;
    }

    setFoldOpen(true);
    setOpenKeys((prev) => {
      let changed = false;
      const next = { ...prev };
      entry.items.forEach((item, idx) => {
        if ((isCommandRunning(item) && item.body) || isFileWriteStreaming(item)) {
          const key = getItemKey(item, idx);
          if (!next[key]) {
            next[key] = true;
            changed = true;
          }
        }
      });
      return changed ? next : prev;
    });
  }, [hasLiveStreamOutput, entry.items, expandRunning]);

  const expandableKeys = useMemo(() => {
    const keys: string[] = [];
    entry.items.forEach((item, idx) => {
      if (isItemExpandable(item)) keys.push(getItemKey(item, idx));
    });
    return keys;
  }, [entry.items]);

  const localAllExpanded =
    foldOpen &&
    (expandableKeys.length === 0 || expandableKeys.every((k) => Boolean(openKeys[k])));
  // Toolbar label follows the last turn-wide command when present; otherwise local fold state.
  const allExpanded = turnExpand ? turnExpand.expand : localAllExpanded;

  const handleToggleAll = () => {
    const expand = !allExpanded;
    if (onToggleTurnExpand) {
      onToggleTurnExpand(expand);
      return;
    }
    applyExpandState(expand);
  };

  const handleToggleItem = (item: TurnActivityItem, idx: number) => {
    const key = getItemKey(item, idx);
    setOpenKeys((prev) => {
      const opening = !prev[key];
      if (opening) {
        userCollapsedRef.current = false;
        requestLazyDetail(item, key);
      }
      return { ...prev, [key]: opening };
    });
  };

  const thinking = isThinkingPhase(entry);
  const thoughtOnly = isThoughtOnly(entry);
  const isLive = entry.upsert || thinking || hasRunningActivity(entry);
  const durationMs = useLiveDurationMs(entry, isLive);
  const displayDurationMs = isLive ? Math.max(durationMs, 1) : durationMs;
  // Show a ticking "Worked for Xs" while tools are running; thought-only puts duration in the header.
  const workedFor = thoughtOnly ? "" : formatWorkedFor(displayDurationMs);
  // Ellipsis is animated via CSS (::after); strip trailing dots from i18n copy.
  const summaryText = thinking
    ? t("thinking", "Thinking").replace(/[.…]+$/u, "")
    : thoughtOnly
      ? formatThoughtWithDuration(displayDurationMs)
      : getSummaryText(entry);
  const showExpandAll = entry.showExpandAll !== false && !thinking;

  return (
    <div className="message-row assistant turn-activity-host">
      {showExpandAll ? (
        <div className="turn-activity-toolbar">
          <button
            type="button"
            className={`turn-activity-toggle-all${allExpanded ? " is-expanded" : ""}`}
            aria-expanded={allExpanded}
            onClick={handleToggleAll}
          >
            {allExpanded ? <ChevronsDownUp size={13} /> : <ChevronsUpDown size={13} />}
            <span className="turn-activity-toggle-label">
              {allExpanded ? t("collapseAll", "Collapse all") : t("expandAll", "Expand all")}
            </span>
          </button>
        </div>
      ) : null}

      <div
        className={`turn-activity${foldOpen && !thinking ? " is-expanded" : ""}${
          thinking ? " is-thinking" : ""
        }${thoughtOnly ? " is-thought-only" : ""}`}
      >
        <button
          type="button"
          className="turn-activity-summary"
          aria-expanded={foldOpen}
          onClick={() => {
            if (thinking) return;
            setFoldOpen((prev) => {
              const next = !prev;
              userCollapsedRef.current = !next;
              return next;
            });
          }}
        >
          {thinking ? (
            <ThinkingOrbIcon className="turn-activity-thinking-orb" />
          ) : thoughtOnly ? (
            <Brain size={14} className="turn-activity-thought-icon" aria-hidden="true" />
          ) : (
            <Wrench size={14} className="turn-activity-wrench" aria-hidden="true" />
          )}
          <span className={`turn-activity-summary-text${thinking ? " is-thinking-text" : ""}`}>
            {summaryText}
          </span>
          {!thinking ? (
            <ChevronDown size={13} className="turn-activity-chevron" aria-hidden="true" />
          ) : null}
        </button>

        {foldOpen && !thinking ? (
          <div className="turn-activity-body">
            {entry.items.map((item, idx) => {
              const key = getItemKey(item, idx);
              return (
                <ActivityStepItem
                  key={key}
                  item={item}
                  open={Boolean(openKeys[key])}
                  onToggle={() => handleToggleItem(item, idx)}
                />
              );
            })}
          </div>
        ) : null}
      </div>

      {workedFor ? (
        <div className="turn-activity-divider">
          <span className="turn-activity-duration" aria-live={isLive ? "polite" : undefined}>
            {workedFor}
          </span>
        </div>
      ) : null}
    </div>
  );
});
