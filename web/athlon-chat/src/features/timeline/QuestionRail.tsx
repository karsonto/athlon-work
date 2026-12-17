import { useCallback, useEffect, useMemo, useState, type RefObject } from "react";
import { type UserEntry } from "../../protocol/types";

export type QuestionRailItem = {
  messageId: string;
  label: string;
};

function summarizeUserText(text: string, maxLen = 18): string {
  const cleaned = text.replace(/\s+/g, " ").trim();
  if (!cleaned) return "…";
  if (cleaned.length <= maxLen) return cleaned;
  return `${cleaned.slice(0, maxLen)}…`;
}

export function buildQuestionRailItems(users: UserEntry[]): QuestionRailItem[] {
  return users.map((entry) => ({
    messageId: entry.messageId,
    label: summarizeUserText(entry.text || ""),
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
  scrollRef,
}: {
  items: QuestionRailItem[];
  scrollRef: RefObject<HTMLDivElement | null>;
}) {
  const [expanded, setExpanded] = useState(false);
  const [activeId, setActiveId] = useState<string | null>(null);

  const ids = useMemo(() => items.map((item) => item.messageId), [items]);

  const syncActive = useCallback(() => {
    const root = scrollRef.current;
    if (!root || ids.length === 0) return;

    // At (or near) the bottom: always highlight the latest question.
    // Distance-to-top-anchor fails here when the last user turn is followed by a long reply.
    const distanceFromBottom =
      root.scrollHeight - root.scrollTop - root.clientHeight;
    if (distanceFromBottom <= 48) {
      const lastId = ids[ids.length - 1] ?? null;
      setActiveId((prev) => (prev === lastId ? prev : lastId));
      return;
    }

    const rootRect = root.getBoundingClientRect();
    const anchorY = rootRect.top + Math.min(120, rootRect.height * 0.22);
    // Last user message that has scrolled past the reading anchor.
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
    if (!root || ids.length < 2) return;

    syncActive();
    root.addEventListener("scroll", syncActive, { passive: true });
    window.addEventListener("resize", syncActive);
    return () => {
      root.removeEventListener("scroll", syncActive);
      window.removeEventListener("resize", syncActive);
    };
  }, [ids, scrollRef, syncActive]);

  useEffect(() => {
    if (ids.length === 0) {
      setActiveId(null);
      return;
    }
    if (!activeId || !ids.includes(activeId)) {
      setActiveId(ids[ids.length - 1] ?? null);
    }
  }, [activeId, ids]);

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

  if (items.length < 2) return null;

  return (
    <nav
      className={`question-rail${expanded ? " is-expanded" : ""}`}
      aria-label="Questions"
      onMouseEnter={() => setExpanded(true)}
      onMouseLeave={() => setExpanded(false)}
      onFocusCapture={() => setExpanded(true)}
      onBlurCapture={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) {
          setExpanded(false);
        }
      }}
    >
      <div className="question-rail-panel">
        {items.map((item) => {
          const active = item.messageId === activeId;
          return (
            <button
              key={item.messageId}
              type="button"
              className={`question-rail-item${active ? " is-active" : ""}`}
              title={item.label}
              aria-current={active ? "true" : undefined}
              onClick={() => jumpTo(item.messageId)}
            >
              <span className="question-rail-label">{item.label}</span>
              <span className="question-rail-tick" aria-hidden="true" />
            </button>
          );
        })}
      </div>
    </nav>
  );
}
