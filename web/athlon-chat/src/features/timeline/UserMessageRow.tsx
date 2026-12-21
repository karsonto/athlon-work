import { memo, useEffect, useMemo, useState } from "react";
import { Check, ChevronsDownUp, ChevronsUpDown, Copy, GitFork, Trash2 } from "lucide-react";
import { type UserEntry } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { timelineStore } from "./timelineStore";
import { parseClarificationAnswers } from "./clarificationAnswers";
import { formatMessageTime, t } from "../../utils/i18n";
import { ClarificationAnswerBubble } from "./ClarificationAnswerBubble";

export const UserMessageRow = memo(function UserMessageRow({
  entry,
  turnExpand,
  onToggleTurnExpand,
}: {
  entry: UserEntry;
  turnExpand?: { generation: number; expand: boolean };
  onToggleTurnExpand?: (expand: boolean) => void;
}) {
  const [copied, setCopied] = useState(false);
  const clarification = useMemo(
    () => (entry.text ? parseClarificationAnswers(entry.text) : null),
    [entry.text]
  );
  const timeText = formatMessageTime(entry.startedAt);
  const showExpandAll = Boolean(entry.showExpandAll && onToggleTurnExpand);
  const allExpanded = turnExpand?.expand ?? false;

  useEffect(() => {
    if (!copied) return;
    const id = window.setTimeout(() => setCopied(false), 1600);
    return () => window.clearTimeout(id);
  }, [copied]);

  const handleCopy = () => {
    postToHost({ type: "copy", text: entry.text });
    if (navigator.clipboard?.writeText) {
      navigator.clipboard.writeText(entry.text).catch(() => {});
    }
    setCopied(true);
  };

  return (
    <div
      className={`message-row user${clarification ? " is-clarification" : ""}`}
      data-message-id={entry.messageId}
    >
      <div className={`message-stack${clarification ? " is-clarification" : ""}`}>
        <div className={`bubble${clarification ? " is-clarification" : ""}`}>
          {entry.images.length > 0 ? (
            <div className="user-image-grid">
              {entry.images.map((img, idx) => {
                const src = img.dataUrl || img.url || "";
                if (!src) return null;
                return (
                  <img
                    key={idx}
                    src={src}
                    alt={img.fileName || ""}
                    className="user-image-thumb"
                    onClick={() => timelineStore.openLightbox(src, img.fileName || "")}
                  />
                );
              })}
            </div>
          ) : null}
          {clarification ? (
            <ClarificationAnswerBubble data={clarification} />
          ) : entry.text ? (
            <div className="user-text">{entry.text}</div>
          ) : null}
        </div>
      </div>

      <div className={`message-footer is-user is-rail${showExpandAll ? " has-expand" : ""}`}>
        <div className="message-footer-main">
          {timeText ? <span className="message-meta">{timeText}</span> : null}
          <div className="message-actions">
            <button
              type="button"
              className={`message-action-btn${copied ? " copied" : ""}`}
              title={copied ? t("copied", "Copied") : t("copy", "Copy")}
              onClick={handleCopy}
            >
              {copied ? <Check size={13} strokeWidth={1.75} /> : <Copy size={13} strokeWidth={1.75} />}
            </button>
            <button
              type="button"
              className="message-action-btn"
              title={t("fork", "Fork")}
              onClick={() => postToHost({ type: "forkChat", messageId: entry.messageId })}
            >
              <GitFork size={13} strokeWidth={1.75} />
            </button>
            <button
              type="button"
              className="message-action-btn is-danger"
              title={t("delete", "Delete")}
              onClick={() => postToHost({ type: "deleteChat", messageId: entry.messageId })}
            >
              <Trash2 size={13} strokeWidth={1.75} />
            </button>
          </div>
        </div>
        {showExpandAll ? (
          <button
            type="button"
            className={`turn-activity-toggle-all${allExpanded ? " is-expanded" : ""}`}
            aria-expanded={allExpanded}
            onClick={() => onToggleTurnExpand?.(!allExpanded)}
          >
            {allExpanded ? <ChevronsDownUp size={13} /> : <ChevronsUpDown size={13} />}
            <span className="turn-activity-toggle-label">
              {allExpanded ? t("collapseAll", "Collapse all") : t("expandAll", "Expand all")}
            </span>
          </button>
        ) : null}
      </div>
    </div>
  );
});
