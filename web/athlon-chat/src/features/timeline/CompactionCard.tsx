import { memo, useState } from "react";
import { ChevronDown } from "lucide-react";
import { type CompactionEntry } from "../../protocol/types";

export const CompactionCard = memo(function CompactionCard({
  entry,
}: {
  entry: CompactionEntry;
}) {
  const [open, setOpen] = useState(false);
  const [techOpen, setTechOpen] = useState(false);

  const techText = [entry.header, entry.detail].filter(Boolean).join("\n\n");
  const statusClass = entry.running
    ? "running"
    : entry.status === "failed"
    ? "failed"
    : "success";

  return (
    <div className="message-row assistant compaction-row">
      <div className={`compaction-checkpoint${open ? " open" : ""}`}>
        <button
          type="button"
          className="compaction-summary-btn"
          onClick={() => setOpen((prev) => !prev)}
        >
          <span className="compaction-title">{entry.title}</span>
          <span className={`tool-status ${statusClass}`}>{entry.status}</span>
          <ChevronDown size={13} className="tool-card-chevron" />
        </button>
        {open ? (
          <div className="compaction-body">
            {entry.summary ? <div className="compaction-summary">{entry.summary}</div> : null}
            {techText && !entry.running ? (
              <div className="compaction-tech">
                <button
                  type="button"
                  className="compaction-tech-label"
                  onClick={() => setTechOpen((prev) => !prev)}
                >
                  {entry.detailsLabel || "Details"}
                </button>
                {techOpen ? <pre className="compaction-detail">{techText}</pre> : null}
              </div>
            ) : null}
          </div>
        ) : null}
      </div>
    </div>
  );
});
