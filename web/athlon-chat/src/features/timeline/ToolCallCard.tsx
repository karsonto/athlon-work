import { memo, useEffect, useState } from "react";
import { ChevronDown, Wrench } from "lucide-react";
import { type ToolCallEntry } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { timelineStore } from "./timelineStore";
import { t } from "../../utils/i18n";
import { MarkdownContent } from "./MarkdownContent";

export const ToolCallCard = memo(function ToolCallCard({
  entry,
  themeVersion,
}: {
  entry: ToolCallEntry;
  themeVersion: number;
}) {
  const [open, setOpen] = useState(entry.awaitingApproval);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    if (entry.awaitingApproval) {
      setOpen(true);
      setSubmitting(false);
    }
  }, [entry.awaitingApproval]);

  const handleApproval = (approved: boolean) => {
    setSubmitting(true);
    postToHost({
      type: "toolApproval",
      toolCallId: entry.toolCallId,
      approved,
    });
  };

  const statusText = entry.awaitingApproval
    ? t("approvalPending", "Awaiting approval")
    : entry.approvalDecision === "approved"
    ? t("allowedStatus", "Allowed")
    : entry.approvalDecision === "denied"
    ? t("deniedStatus", "Denied")
    : entry.status === "running"
    ? t("running", "Running")
    : entry.status === "failed"
    ? t("failed", "Failed")
    : t("succeeded", "Done");

  return (
    <div className="message-row assistant tool-row">
      <div className={`tool-card${open ? " open" : ""}`} data-tool-call-id={entry.toolCallId}>
        <button
          type="button"
          className="tool-card-summary"
          onClick={() => setOpen((prev) => !prev)}
        >
          <Wrench size={13} className="tool-card-icon" />
          <span className="tool-card-name">{entry.toolName}</span>
          <span className={`tool-status ${entry.status}`}>{statusText}</span>
          <ChevronDown size={13} className="tool-card-chevron" />
        </button>

        {open ? (
          <div className="tool-body">
            {entry.awaitingApproval ? (
              <div className="tool-approval">
                <div className="tool-approval-title">
                  {t("approvalTitle", "Tool Approval Required")}
                </div>
                <div className="tool-approval-description">
                  {t("approvalDescription", "Review arguments before allowing execution.")}
                </div>
                {entry.approvalArgs ? (
                  <pre className="tool-pre tool-approval-arguments">{entry.approvalArgs}</pre>
                ) : null}
                <div className="tool-approval-actions">
                  <button
                    type="button"
                    className="tool-approval-button deny"
                    disabled={submitting}
                    onClick={() => handleApproval(false)}
                  >
                    {t("deny", "Deny")}
                  </button>
                  <button
                    type="button"
                    className="tool-approval-button approve"
                    disabled={submitting}
                    onClick={() => handleApproval(true)}
                  >
                    {t("approve", "Approve")}
                  </button>
                </div>
              </div>
            ) : entry.approvalDecision ? (
              <div className={`tool-approval-result ${entry.approvalDecision}`}>
                {entry.approvalDecision === "approved"
                  ? t("approved", "Approved")
                  : t("denied", "Denied")}
              </div>
            ) : null}

            {entry.args ? <pre className="tool-pre tool-args">{entry.args}</pre> : null}
            {entry.output ? <pre className="tool-pre tool-output">{entry.output}</pre> : null}
            {entry.resultMarkdown ? (
              <MarkdownContent
                content={entry.resultMarkdown}
                themeVersion={themeVersion}
                className="tool-result-html"
              />
            ) : null}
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
          </div>
        ) : null}
      </div>
    </div>
  );
});
