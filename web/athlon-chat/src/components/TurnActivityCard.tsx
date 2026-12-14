import { memo, useEffect, useMemo, useRef, useState } from "react";
import { ChevronDown, ChevronsDownUp, ChevronsUpDown, Wrench } from "lucide-react";
import { type TurnActivityEntry, type TurnActivityItem } from "../protocol/types";
import { postToHost } from "../protocol/bridge";
import { formatWorkedFor, t } from "../utils/i18n";
import { DiffLinesView } from "./DiffLinesView";
import { FileWriteStreamView, countContentLines } from "./FileWriteStreamView";

function getItemKey(item: TurnActivityItem, idx: number): string {
  return item.toolCallId || item.messageId || `${item.kind}-${idx}`;
}

function isItemExpandable(item: TurnActivityItem): boolean {
  if (item.kind === "thought") return false;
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

function getSummaryText(entry: TurnActivityEntry): string {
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
  if (toolCount === 1) return t("toolsUsedOne", "1 tool used");
  if (toolCount > 1) return t("toolsUsedMany", "{0} tools used").replace("{0}", String(toolCount));
  if (entry.thoughtCount === 1) return t("thoughtsOne", "Thought");
  if (entry.thoughtCount > 1) {
    return t("thoughtsMany", "{0} thoughts").replace("{0}", String(entry.thoughtCount));
  }
  return t("thinking", "Working…");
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

  if (item.kind === "thought") {
    return (
      <div className="turn-activity-item has-thought">
        <div className="turn-activity-thought-label">
          {item.verb || t("thought", "Thought")}
        </div>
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
}: {
  entry: TurnActivityEntry;
}) {
  const hasLiveStreamOutput = entry.items.some(
    (item) =>
      (isCommandRunning(item) && Boolean(item.body)) || isFileWriteStreaming(item)
  );

  const initialOpenKeys = useMemo(() => {
    const keys: Record<string, boolean> = {};
    entry.items.forEach((item, idx) => {
      if ((isCommandRunning(item) && item.body) || isFileWriteStreaming(item)) {
        keys[getItemKey(item, idx)] = true;
      }
    });
    return keys;
  }, [entry.items]);

  const [foldOpen, setFoldOpen] = useState(hasLiveStreamOutput);
  const [openKeys, setOpenKeys] = useState<Record<string, boolean>>(initialOpenKeys);
  const requestedDetailRef = useRef<Set<string>>(new Set());

  useEffect(() => {
    if (hasLiveStreamOutput) {
      setFoldOpen(true);
      setOpenKeys((prev) => {
        const next = { ...prev };
        entry.items.forEach((item, idx) => {
          if ((isCommandRunning(item) && item.body) || isFileWriteStreaming(item)) {
            next[getItemKey(item, idx)] = true;
          }
        });
        return next;
      });
    }
  }, [hasLiveStreamOutput, entry.items]);

  const expandableKeys = useMemo(() => {
    const keys: string[] = [];
    entry.items.forEach((item, idx) => {
      if (isItemExpandable(item)) keys.push(getItemKey(item, idx));
    });
    return keys;
  }, [entry.items]);

  const allExpanded =
    foldOpen &&
    (expandableKeys.length === 0 || expandableKeys.every((k) => Boolean(openKeys[k])));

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

  const handleToggleAll = () => {
    const expand = !allExpanded;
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

  const handleToggleItem = (item: TurnActivityItem, idx: number) => {
    const key = getItemKey(item, idx);
    setOpenKeys((prev) => {
      const opening = !prev[key];
      if (opening) requestLazyDetail(item, key);
      return { ...prev, [key]: opening };
    });
  };

  const workedFor = formatWorkedFor(entry.durationMs);

  return (
    <div className="message-row assistant turn-activity-host">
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

      <div className={`turn-activity${foldOpen ? " is-expanded" : ""}`}>
        <button
          type="button"
          className="turn-activity-summary"
          aria-expanded={foldOpen}
          onClick={() => setFoldOpen((prev) => !prev)}
        >
          <Wrench size={14} className="turn-activity-wrench" aria-hidden="true" />
          <span className="turn-activity-summary-text">{getSummaryText(entry)}</span>
          <ChevronDown size={13} className="turn-activity-chevron" aria-hidden="true" />
        </button>

        {foldOpen ? (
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
          <span className="turn-activity-duration">{workedFor}</span>
        </div>
      ) : null}
    </div>
  );
});
