import { memo } from "react";
import { type DiffLineItem } from "../../protocol/types";
import { t } from "../../utils/i18n";

export const DiffLinesView = memo(function DiffLinesView({
  lines,
}: {
  lines?: DiffLineItem[] | null;
}) {
  if (!lines || !lines.length) {
    return <div className="diff-empty">{t("noDiffAvailable", "No diff available")}</div>;
  }

  return (
    <>
      {lines.map((line, idx) => {
        const kind = (line.kind || "").toLowerCase();
        if (kind === "collapsed") {
          const label = t("unmodifiedLines", "{0} unmodified lines").replace(
            "{0}",
            String(line.count || 0)
          );
          return (
            <div key={idx} className="diff-line collapsed">
              {label}
            </div>
          );
        }
        const css =
          kind === "added"
            ? "add"
            : kind === "removed"
            ? "del"
            : kind === "hunkheader"
            ? "hunk"
            : kind === "header"
            ? "header"
            : "ctx";
        const prefix =
          kind === "added"
            ? "+"
            : kind === "removed"
            ? "-"
            : kind === "hunkheader" || kind === "header"
            ? ""
            : " ";
        return (
          <div key={idx} className={`diff-line ${css}`}>
            <span className="diff-line-prefix">{prefix}</span>
            <span className="diff-line-text">{line.text || ""}</span>
          </div>
        );
      })}
    </>
  );
});
