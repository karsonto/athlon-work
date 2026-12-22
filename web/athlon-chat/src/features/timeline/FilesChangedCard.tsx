import { memo, useState } from "react";
import { ChevronDown, FileDiff } from "lucide-react";
import { type FilesChangedEntry } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { getFileBadgeInfo, t } from "../../utils/i18n";
import { DiffLinesView } from "./DiffLinesView";

const INITIAL_VISIBLE = 5;

export const FilesChangedCard = memo(function FilesChangedCard({
  entry,
}: {
  entry: FilesChangedEntry;
}) {
  const [showAll, setShowAll] = useState(false);
  const [openPaths, setOpenPaths] = useState<Record<string, boolean>>({});
  // Collapsed by the same affordance the composer Tasks panel uses: a chevron header
  // that hides the list but keeps the card's actions reachable.
  // Folded by default; the title, +N/-N counts and Review stay reachable.
  const [collapsed, setCollapsed] = useState(true);

  const files = entry.files;
  const totalAdded = files.reduce((s, f) => s + (Number(f.added) || 0), 0);
  const totalRemoved = files.reduce((s, f) => s + (Number(f.removed) || 0), 0);
  const visible = showAll ? files : files.slice(0, INITIAL_VISIBLE);
  const remaining = files.length - visible.length;

  const title =
    files.length === 1
      ? t("filesChangedOne", "1 File Changed")
      : t("filesChangedMany", "{0} Files Changed").replace("{0}", String(files.length));

  return (
    <div className="message-row assistant files-changed-host">
      <div className={`files-changed-card${collapsed ? " is-collapsed" : ""}`}>
        <div className="files-changed-header">
          <button
            type="button"
            className="files-changed-title-wrap files-changed-toggle"
            aria-expanded={!collapsed}
            aria-label={collapsed ? "Expand files" : "Collapse files"}
            onClick={() => setCollapsed((prev) => !prev)}
          >
            <ChevronDown size={13} className="files-changed-chevron" aria-hidden="true" />
            <FileDiff size={14} className="files-changed-icon" />
            <span className="files-changed-title">{title}</span>
            <span className="turn-activity-counts">
              {totalAdded > 0 ? <span className="turn-activity-add">+{totalAdded}</span> : null}
              {totalRemoved > 0 ? <span className="turn-activity-del">-{totalRemoved}</span> : null}
            </span>
          </button>
          <button
            type="button"
            className="files-changed-review-btn"
            onClick={() =>
              postToHost({
                type: "reviewFiles",
                entryId: entry.key,
                path: "",
              })
            }
          >
            {t("filesChangedReview", "Review")}
          </button>
        </div>

        {collapsed ? null : (
          <div className="files-changed-list">
          {visible.map((file) => {
            const hasDiff = Boolean(file.lines && file.lines.length > 0);
            const open = Boolean(openPaths[file.path]);
            const badge = getFileBadgeInfo(file.path);
            return (
              <div
                key={file.path}
                className={`files-changed-item${open ? " open" : ""}`}
              >
                <button
                  type="button"
                  className="files-changed-row"
                  onClick={() => {
                    // Always open the WPF Changes tab for this turn; optionally
                    // also expand an inline diff when the event carried lines.
                    postToHost({
                      type: "reviewFiles",
                      entryId: entry.key,
                      path: file.path || "",
                    });
                    if (hasDiff) {
                      setOpenPaths((prev) => ({ ...prev, [file.path]: !prev[file.path] }));
                    }
                  }}
                >
                  <span
                    className="files-changed-badge"
                    style={
                      badge.token
                        ? ({
                            "--ft-color": `var(--file-icon-${badge.token}, var(--file-icon-file))`,
                          } as React.CSSProperties)
                        : undefined
                    }
                  >
                    {badge.label}
                  </span>
                  <span className="files-changed-path" title={file.path}>
                    {file.path}
                  </span>
                  <span className="turn-activity-item-counts">
                    {file.added ? <span className="turn-activity-add">+{file.added}</span> : null}
                    {file.removed ? (
                      <span className="turn-activity-del">-{file.removed}</span>
                    ) : null}
                  </span>
                  {hasDiff ? (
                    <ChevronDown size={13} className="turn-activity-item-chevron" />
                  ) : null}
                </button>
                {open && hasDiff ? (
                  <div className="turn-activity-diff">
                    <DiffLinesView lines={file.lines} />
                  </div>
                ) : null}
              </div>
            );
          })}

          {remaining > 0 ? (
            <button
              type="button"
              className="files-changed-more"
              onClick={() => setShowAll(true)}
            >
              {t("filesChangedShowMore", "Show {0} more").replace("{0}", String(remaining))}
            </button>
          ) : null}
        </div>
        )}
      </div>
    </div>
  );
});
