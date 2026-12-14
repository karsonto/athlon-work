import { memo, useEffect, useMemo, useState } from "react";
import { Check, Copy, GitFork } from "lucide-react";
import { type UserEntry } from "../protocol/types";
import { postToHost } from "../protocol/bridge";
import { timelineStore } from "../state/timelineStore";
import { parseClarificationAnswers } from "../utils/clarificationAnswers";
import { t } from "../utils/i18n";
import { ClarificationAnswerBubble } from "./ClarificationAnswerBubble";

export const UserMessageRow = memo(function UserMessageRow({
  entry,
}: {
  entry: UserEntry;
}) {
  const [copied, setCopied] = useState(false);
  const clarification = useMemo(
    () => (entry.text ? parseClarificationAnswers(entry.text) : null),
    [entry.text]
  );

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
      <div className="message-stack">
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
        <div className="message-actions">
          <button
            type="button"
            className={`message-action-btn${copied ? " copied" : ""}`}
            title={copied ? t("copied", "Copied") : t("copy", "Copy")}
            onClick={handleCopy}
          >
            {copied ? <Check size={14} /> : <Copy size={14} />}
          </button>
          <button
            type="button"
            className="message-action-btn"
            title={t("fork", "Fork")}
            onClick={() => postToHost({ type: "forkChat", messageId: entry.messageId })}
          >
            <GitFork size={14} />
          </button>
        </div>
      </div>
    </div>
  );
});
