import { useEffect, useMemo, useState } from "react";
import { type TimelineEntry, type UserEntry } from "../protocol/types";

function previewUserText(text: string): string {
  const cleaned = text.replace(/\s+/g, " ").trim();
  if (!cleaned) return "…";
  if (cleaned.length <= 14) return cleaned;
  return `${cleaned.slice(0, 14)}…`;
}

function cssEscape(value: string): string {
  if (typeof CSS !== "undefined" && typeof CSS.escape === "function") {
    return CSS.escape(value);
  }
  return value.replace(/["\\]/g, "\\$&");
}

function collectUserEntries(entries: TimelineEntry[]): UserEntry[] {
  return entries.filter((entry): entry is UserEntry => entry.kind === "user");
}

export function UserQuestionRail({
  entries,
  scrollParent,
}: {
  entries: TimelineEntry[];
  scrollParent: HTMLElement | null;
}) {
  const users = useMemo(() => collectUserEntries(entries), [entries]);
  const [expanded, setExpanded] = useState(false);
  const [activeId, setActiveId] = useState<string | null>(null);

  useEffect(() => {
    if (!scrollParent || users.length < 2) {
      setActiveId(null);
      return;
    }

    const updateActive = () => {
      const anchorY = scrollParent.getBoundingClientRect().top + scrollParent.clientHeight * 0.28;
      let bestId: string | null = null;
      let bestDist = Number.POSITIVE_INFINITY;
      for (const user of users) {
        const node = scrollParent.querySelector<HTMLElement>(
          `.message-row.user[data-message-id="${cssEscape(user.messageId)}"]`
        );
        if (!node) continue;
        const rect = node.getBoundingClientRect();
        const dist = Math.abs(rect.top - anchorY);
        if (dist < bestDist) {
          bestDist = dist;
          bestId = user.messageId;
        }
      }
      setActiveId((prev) => (prev === bestId ? prev : bestId));
    };

    updateActive();
    scrollParent.addEventListener("scroll", updateActive, { passive: true });
    window.addEventListener("resize", updateActive);
    return () => {
      scrollParent.removeEventListener("scroll", updateActive);
      window.removeEventListener("resize", updateActive);
    };
  }, [scrollParent, users]);

  if (users.length < 2) return null;

  const jumpTo = (messageId: string) => {
    if (!scrollParent) return;
    const node = scrollParent.querySelector<HTMLElement>(
      `.message-row.user[data-message-id="${cssEscape(messageId)}"]`
    );
    if (!node) return;
    node.scrollIntoView({ behavior: "smooth", block: "start" });
    setActiveId(messageId);
  };

  return (
    <aside
      className={`user-question-rail${expanded ? " is-expanded" : ""}`}
      aria-label="Question navigator"
      onMouseEnter={() => setExpanded(true)}
      onMouseLeave={() => setExpanded(false)}
    >
      <div className="user-question-rail-track">
        {users.map((user) => {
          const active = user.messageId === activeId;
          const label = previewUserText(user.text);
          return (
            <button
              key={user.messageId}
              type="button"
              className={`user-question-rail-item${active ? " is-active" : ""}`}
              title={label}
              aria-label={label}
              aria-current={active ? "true" : undefined}
              onClick={() => jumpTo(user.messageId)}
            >
              <span className="user-question-rail-label">{label}</span>
              <span className="user-question-rail-tick" aria-hidden="true" />
            </button>
          );
        })}
      </div>
    </aside>
  );
}
