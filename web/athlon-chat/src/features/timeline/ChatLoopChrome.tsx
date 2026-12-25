import { useEffect, useMemo, useRef, useState, type RefObject } from "react";
import { ChevronDown, Search, X } from "lucide-react";
import { composerStore } from "../composer/composerStore";
import { ipcClient } from "../../protocol/ipc";
import { t } from "../../utils/i18n";

function collectMatchIds(query: string): string[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];
  const rows = document.querySelectorAll<HTMLElement>("#messages [data-message-id]");
  const ids: string[] = [];
  rows.forEach((row) => {
    const id = row.dataset.messageId;
    if (id && (row.textContent || "").toLowerCase().includes(q)) {
      ids.push(id);
    }
  });
  return ids;
}

function scrollToMessage(id: string) {
  const row = document.querySelector<HTMLElement>(`#messages [data-message-id="${CSS.escape(id)}"]`);
  row?.scrollIntoView({ block: "center", behavior: "smooth" });
}

export function ChatLoopChrome({
  scrollRef,
  sessionId,
  entryCount,
}: {
  scrollRef: RefObject<HTMLDivElement | null>;
  sessionId: string | null;
  entryCount: number;
}) {
  const [pinned, setPinned] = useState(true);
  const [unseen, setUnseen] = useState(0);
  const [findOpen, setFindOpen] = useState(false);
  const [findQuery, setFindQuery] = useState("");
  const [findIndex, setFindIndex] = useState(0);
  const [quote, setQuote] = useState<{ text: string; x: number; y: number } | null>(null);
  const lastCountRef = useRef(entryCount);
  const lastSessionRef = useRef(sessionId);

  const matchIds = useMemo(() => (findOpen ? collectMatchIds(findQuery) : []), [findOpen, findQuery, entryCount]);

  useEffect(() => {
    if (lastSessionRef.current !== sessionId) {
      lastSessionRef.current = sessionId;
      lastCountRef.current = entryCount;
      setUnseen(0);
      setPinned(true);
      setFindOpen(false);
      setFindQuery("");
      setQuote(null);
    }
  }, [sessionId, entryCount]);

  useEffect(() => {
    const grew = entryCount > lastCountRef.current;
    lastCountRef.current = entryCount;
    if (grew && !pinned) {
      setUnseen((n) => n + 1);
    }
    if (pinned) setUnseen(0);
  }, [entryCount, pinned]);

  useEffect(() => {
    const el = scrollRef.current;
    if (!el) return;
    const onScroll = () => {
      const gap = el.scrollHeight - el.scrollTop - el.clientHeight;
      const nextPinned = gap < 96;
      setPinned(nextPinned);
      if (nextPinned) setUnseen(0);
    };
    el.addEventListener("scroll", onScroll, { passive: true });
    onScroll();
    return () => el.removeEventListener("scroll", onScroll);
  }, [scrollRef, sessionId]);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "f") {
        event.preventDefault();
        setFindOpen(true);
      } else if (event.key === "Escape") {
        setFindOpen(false);
        setQuote(null);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  useEffect(() => {
    const onMouseUp = () => {
      const sel = window.getSelection();
      const text = sel?.toString().trim() ?? "";
      if (!text || !sel || sel.rangeCount === 0) {
        setQuote(null);
        return;
      }
      const node = sel.anchorNode;
      const host = node instanceof Element ? node : node?.parentElement;
      if (!host?.closest("#messages")) {
        setQuote(null);
        return;
      }
      const rect = sel.getRangeAt(0).getBoundingClientRect();
      setQuote({ text, x: rect.left + rect.width / 2, y: Math.max(12, rect.top - 8) });
    };
    document.addEventListener("mouseup", onMouseUp);
    return () => document.removeEventListener("mouseup", onMouseUp);
  }, []);

  useEffect(() => {
    if (!findOpen || matchIds.length === 0) return;
    const id = matchIds[Math.min(findIndex, matchIds.length - 1)];
    if (id) scrollToMessage(id);
  }, [findOpen, findIndex, matchIds]);

  const jumpToBottom = () => {
    const el = scrollRef.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
    setPinned(true);
    setUnseen(0);
  };

  const applyQuote = () => {
    if (!quote) return;
    const current = composerStore.getSnapshot().composerText || "";
    const block = quote.text
      .split("\n")
      .map((line) => `> ${line}`)
      .join("\n");
    const next = current.trim().length > 0 ? `${current.replace(/\s+$/, "")}\n\n${block}\n\n` : `${block}\n\n`;
    composerStore.setLocalText(next);
    void ipcClient.invoke("composer.setText", { text: next }).catch(() => {});
    setQuote(null);
    window.getSelection()?.removeAllRanges();
  };

  return (
    <>
      {!pinned ? (
        <button type="button" className="chat-follow-bottom" onClick={jumpToBottom}>
          <ChevronDown size={14} />
          <span>
            {t("jumpToLatest", "Jump to latest")}
            {unseen > 0 ? ` · ${unseen}` : ""}
          </span>
        </button>
      ) : null}

      {findOpen ? (
        <div className="chat-find-bar" role="search">
          <Search size={13} />
          <input
            autoFocus
            value={findQuery}
            placeholder={t("findInChat", "Find in conversation")}
            onChange={(e) => {
              setFindQuery(e.target.value);
              setFindIndex(0);
            }}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault();
                if (matchIds.length === 0) return;
                setFindIndex((i) => (e.shiftKey ? (i - 1 + matchIds.length) % matchIds.length : (i + 1) % matchIds.length));
              }
            }}
          />
          <span className="chat-find-count">
            {matchIds.length === 0 ? "0" : `${Math.min(findIndex, matchIds.length - 1) + 1}/${matchIds.length}`}
          </span>
          <button type="button" className="chat-find-close" onClick={() => setFindOpen(false)} aria-label="Close">
            <X size={13} />
          </button>
        </div>
      ) : null}

      {quote ? (
        <button
          type="button"
          className="chat-quote-btn"
          style={{ left: quote.x, top: quote.y }}
          onMouseDown={(e) => e.preventDefault()}
          onClick={applyQuote}
        >
          {t("quote", "Quote")}
        </button>
      ) : null}
    </>
  );
}
