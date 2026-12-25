import { useCallback, useEffect, useMemo, useRef, useState, type RefObject } from "react";
import { type TimelineEntry } from "../../protocol/types";
import { toSpeakableText } from "../../utils/i18n";

const TL_MIN_W = 10;
const TL_MAX_W = 22;
const TL_MIN_MSGS = 5;
const TL_CLOSE_MS = 140;

export type QuestionRailItem = {
  messageId: string;
  title: string;
  body: string;
  length: number;
  tickWidth: number;
};

function clipPreview(text: string, maxLen: number): string {
  const cleaned = text.replace(/\s+/g, " ").trim();
  if (!cleaned) return "";
  if (cleaned.length <= maxLen) return cleaned;
  return `${cleaned.slice(0, maxLen)}…`;
}

function tickWidthFor(length: number, minL: number, maxL: number): number {
  if (maxL <= minL) return (TL_MIN_W + TL_MAX_W) / 2;
  const r = (length - minL) / (maxL - minL);
  return Math.round((TL_MIN_W + r * (TL_MAX_W - TL_MIN_W)) * 4) / 4;
}

export function conversationMessageCount(entries: TimelineEntry[]): number {
  let n = 0;
  for (const entry of entries) {
    if (entry.kind === "user" || entry.kind === "assistant") n += 1;
  }
  return n;
}

export function buildQuestionRailItems(entries: TimelineEntry[]): QuestionRailItem[] {
  const turns: Array<Omit<QuestionRailItem, "tickWidth">> = [];
  let current = -1;
  for (const entry of entries) {
    if (entry.kind === "user") {
      const title = (entry.text || "").replace(/\s+/g, " ").trim();
      turns.push({
        messageId: entry.messageId,
        title,
        body: "",
        length: title.length,
      });
      current = turns.length - 1;
      continue;
    }
    if (entry.kind === "assistant" && current >= 0) {
      const text = toSpeakableText(entry.markdown || "");
      if (!text) continue;
      const turn = turns[current];
      turn.body = turn.body ? `${turn.body} ${text}` : text;
      turn.length += text.length;
    }
  }

  let minL = 0;
  let maxL = 1;
  turns.forEach((turn, index) => {
    if (index === 0 || turn.length < minL) minL = turn.length;
    if (turn.length > maxL) maxL = turn.length;
  });

  return turns.map((turn) => ({
    ...turn,
    tickWidth: tickWidthFor(turn.length, minL, maxL),
  }));
}

function findUserMessageNode(
  root: HTMLElement,
  messageId: string
): HTMLElement | null {
  const nodes = root.querySelectorAll<HTMLElement>(".message-row.user[data-message-id]");
  for (const node of nodes) {
    if (node.dataset.messageId === messageId) return node;
  }
  return null;
}

export function QuestionRail({
  items,
  messageCount,
  scrollRef,
}: {
  items: QuestionRailItem[];
  messageCount: number;
  scrollRef: RefObject<HTMLDivElement | null>;
}) {
  const [activeId, setActiveId] = useState<string | null>(null);
  const [hoverIndex, setHoverIndex] = useState<number | null>(null);
  const closeTimerRef = useRef<number | null>(null);
  const panelRef = useRef<HTMLDivElement | null>(null);
  const [cardTop, setCardTop] = useState(0);

  const ids = useMemo(() => items.map((item) => item.messageId), [items]);
  const visible = messageCount > TL_MIN_MSGS && items.length > 0;

  const clearCloseTimer = () => {
    if (closeTimerRef.current != null) {
      window.clearTimeout(closeTimerRef.current);
      closeTimerRef.current = null;
    }
  };

  const openHover = (index: number, target?: HTMLElement | null) => {
    clearCloseTimer();
    setHoverIndex(index);
    const panel = panelRef.current;
    const item = target ?? panel?.querySelectorAll<HTMLElement>(".question-rail-item")[index];
    if (panel && item) {
      setCardTop(item.offsetTop - panel.scrollTop + item.offsetHeight / 2);
    }
  };

  const scheduleClose = () => {
    clearCloseTimer();
    closeTimerRef.current = window.setTimeout(() => {
      setHoverIndex(null);
      closeTimerRef.current = null;
    }, TL_CLOSE_MS);
  };

  const syncActive = useCallback(() => {
    const root = scrollRef.current;
    if (!root || ids.length === 0) return;

    const distanceFromBottom =
      root.scrollHeight - root.scrollTop - root.clientHeight;
    if (distanceFromBottom <= 48) {
      const lastId = ids[ids.length - 1] ?? null;
      setActiveId((prev) => (prev === lastId ? prev : lastId));
      return;
    }

    const rootRect = root.getBoundingClientRect();
    const anchorY = rootRect.top + Math.min(120, rootRect.height * 0.22);
    let bestId = ids[0];
    for (const id of ids) {
      const node = findUserMessageNode(root, id);
      if (!node) continue;
      const rect = node.getBoundingClientRect();
      if (rect.top <= anchorY) {
        bestId = id;
        continue;
      }
      break;
    }

    setActiveId((prev) => (prev === bestId ? prev : bestId));
  }, [ids, scrollRef]);

  useEffect(() => {
    const root = scrollRef.current;
    if (!root || !visible) return;

    syncActive();
    root.addEventListener("scroll", syncActive, { passive: true });
    window.addEventListener("resize", syncActive);
    return () => {
      root.removeEventListener("scroll", syncActive);
      window.removeEventListener("resize", syncActive);
    };
  }, [ids, scrollRef, syncActive, visible]);

  useEffect(() => {
    if (ids.length === 0) {
      setActiveId(null);
      return;
    }
    if (!activeId || !ids.includes(activeId)) {
      setActiveId(ids[ids.length - 1] ?? null);
    }
  }, [activeId, ids]);

  useEffect(() => () => clearCloseTimer(), []);

  const jumpTo = (messageId: string) => {
    const root = scrollRef.current;
    if (!root) return;
    const node = findUserMessageNode(root, messageId);
    if (!node) return;
    const rootRect = root.getBoundingClientRect();
    const nodeRect = node.getBoundingClientRect();
    const nextTop = root.scrollTop + (nodeRect.top - rootRect.top) - 24;
    root.scrollTo({ top: Math.max(0, nextTop), behavior: "smooth" });
    setActiveId(messageId);
  };

  if (!visible) return null;

  const hoverItem = hoverIndex != null ? items[hoverIndex] : null;
  const dense = items.length > 36;

  return (
    <nav
      className={`question-rail${dense ? " is-dense" : ""}`}
      aria-label="Conversation timeline"
      onMouseLeave={scheduleClose}
      onBlurCapture={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) {
          scheduleClose();
        }
      }}
    >
      <div className="question-rail-panel" ref={panelRef}>
        {items.map((item, index) => {
          const active = item.messageId === activeId;
          const hovered = hoverIndex === index;
          const width = hovered || active ? item.tickWidth : item.tickWidth * 0.55;
          return (
            <button
              key={item.messageId}
              type="button"
              className={`question-rail-item${active ? " is-active" : ""}${
                hovered ? " is-hovered" : ""
              }`}
              aria-current={active ? "true" : undefined}
              aria-label={item.title || "Turn"}
              onMouseEnter={(e) => openHover(index, e.currentTarget)}
              onFocus={(e) => openHover(index, e.currentTarget)}
              onClick={() => jumpTo(item.messageId)}
            >
              <span
                className="question-rail-tick"
                aria-hidden="true"
                style={{ width: `${width}px` }}
              />
            </button>
          );
        })}
      </div>
      {hoverItem && hoverIndex != null ? (
        <div
          className="question-rail-card"
          style={{ top: `${cardTop}px` }}
          onMouseEnter={() => openHover(hoverIndex)}
          onClick={() => jumpTo(hoverItem.messageId)}
        >
          <div className="question-rail-card-title">
            {clipPreview(hoverItem.title, 96) || "…"}
          </div>
          {hoverItem.body ? (
            <div className="question-rail-card-body">{clipPreview(hoverItem.body, 180)}</div>
          ) : null}
        </div>
      ) : null}
    </nav>
  );
}
