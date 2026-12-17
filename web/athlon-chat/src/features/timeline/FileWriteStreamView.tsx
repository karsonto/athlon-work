import { memo, useEffect, useMemo, useRef } from "react";

const MAX_VISIBLE_LINES = 400;

/** Cursor-style Wrote panel: line numbers + green "+" rows that grow as content streams. */
export const FileWriteStreamView = memo(function FileWriteStreamView({
  content,
  streaming = false,
}: {
  content: string;
  streaming?: boolean;
}) {
  const scrollerRef = useRef<HTMLDivElement>(null);

  const lines = useMemo(() => {
    if (!content) return [] as string[];
    // Keep a trailing empty line when the stream ends with \n so the next line can appear.
    const raw = content.split("\n");
    if (raw.length > 0 && raw[raw.length - 1] === "") {
      raw.pop();
    }
    return raw;
  }, [content]);

  const hidden = Math.max(0, lines.length - MAX_VISIBLE_LINES);
  const visible = hidden > 0 ? lines.slice(hidden) : lines;

  useEffect(() => {
    const el = scrollerRef.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
  }, [content, streaming]);

  if (!lines.length && !streaming) {
    return null;
  }

  return (
    <div className="file-write-stream" ref={scrollerRef}>
      {hidden > 0 ? (
        <div className="file-write-stream-truncated">
          … {hidden} lines above
        </div>
      ) : null}
      {visible.map((text, idx) => {
        const lineNo = hidden + idx + 1;
        return (
          <div key={lineNo} className="file-write-line">
            <span className="file-write-line-no">{lineNo}</span>
            <span className="file-write-line-prefix">+</span>
            <span className="file-write-line-text">{text || " "}</span>
          </div>
        );
      })}
      {streaming && lines.length === 0 ? (
        <div className="file-write-line is-waiting">
          <span className="file-write-line-no"> </span>
          <span className="file-write-line-prefix">+</span>
          <span className="file-write-line-text file-write-caret"> </span>
        </div>
      ) : null}
      {streaming && lines.length > 0 ? <div className="file-write-caret-row" aria-hidden="true" /> : null}
    </div>
  );
});

export function countContentLines(content: string | null | undefined): number {
  if (!content) return 0;
  const raw = content.split("\n");
  if (raw.length > 0 && raw[raw.length - 1] === "") {
    return Math.max(0, raw.length - 1);
  }
  return raw.length;
}
