import { useEffect, useRef, useSyncExternalStore } from "react";
import { timelineStore } from "./state/timelineStore";
import { postToHost } from "./protocol/bridge";
import { type TimelineEntry } from "./protocol/types";
import { t } from "./utils/i18n";
import { UserMessageRow } from "./components/UserMessageRow";
import { AssistantMessageRow } from "./components/AssistantMessageRow";
import { TurnActivityCard } from "./components/TurnActivityCard";
import { FilesChangedCard } from "./components/FilesChangedCard";
import { ToolCallCard } from "./components/ToolCallCard";
import { PlanClarifyCard, PlanReadyCard } from "./components/PlanCards";
import { CompactionCard } from "./components/CompactionCard";
import { ImageLightbox } from "./components/ImageLightbox";

function renderEntry(
  entry: TimelineEntry,
  ttsEnabled: boolean,
  ttsMessageId: string | null,
  ttsState: "idle" | "playing" | "error",
  themeVersion: number
) {
  switch (entry.kind) {
    case "user":
      return <UserMessageRow key={entry.key} entry={entry} />;
    case "assistant":
      return (
        <AssistantMessageRow
          key={entry.key}
          entry={entry}
          ttsEnabled={ttsEnabled}
          ttsState={ttsState}
          isTtsActive={ttsMessageId === entry.messageId}
          themeVersion={themeVersion}
        />
      );
    case "turnActivity":
      return <TurnActivityCard key={entry.key} entry={entry} />;
    case "filesChanged":
      return <FilesChangedCard key={entry.key} entry={entry} />;
    case "toolCall":
      return <ToolCallCard key={entry.key} entry={entry} themeVersion={themeVersion} />;
    case "compaction":
      return <CompactionCard key={entry.key} entry={entry} />;
    case "planClarify":
      return <PlanClarifyCard key={entry.key} entry={entry} />;
    case "planReady":
      return <PlanReadyCard key={entry.key} entry={entry} themeVersion={themeVersion} />;
    case "overflowNotice":
      return (
        <div key={entry.key} className="message-row assistant overflow-notice">
          {entry.text}
        </div>
      );
  }
}

export function App() {
  const state = useSyncExternalStore(
    timelineStore.subscribe,
    timelineStore.getSnapshot,
    timelineStore.getSnapshot
  );
  const scrollRef = useRef<HTMLDivElement>(null);
  const pinnedToBottomRef = useRef(true);

  useEffect(() => {
    const el = scrollRef.current;
    if (!el) return;
    if (state.pendingScrollTop !== null) {
      el.scrollTop = state.pendingScrollTop;
      timelineStore.consumePendingScrollTop();
      const gap = el.scrollHeight - el.scrollTop - el.clientHeight;
      pinnedToBottomRef.current = gap < 96;
      return;
    }
    if (state.forceScroll || pinnedToBottomRef.current) {
      el.scrollTop = el.scrollHeight;
    }
  }, [state.scrollRequestCount, state.forceScroll, state.pendingScrollTop, state.entries.length]);

  const handleScroll = () => {
    const el = scrollRef.current;
    if (!el) return;
    timelineStore.setCurrentScrollTop(el.scrollTop);
    const gap = el.scrollHeight - el.scrollTop - el.clientHeight;
    pinnedToBottomRef.current = gap < 96;

    if (el.scrollTop < 48 && state.hasOlderMessages && !state.loadingOlder) {
      timelineStore.setLoadingOlder(true);
      postToHost({ type: "loadOlder" });
    }
  };

  return (
    <>
      <div id="chat-scroll" ref={scrollRef} onScroll={handleScroll}>
        <div id="empty-state" className="empty-state" aria-hidden="true" />
        <div id="messages">
          {state.hasOlderMessages ? (
            <div className="load-older-bar">
              <button
                type="button"
                className="load-older-btn"
                disabled={state.loadingOlder}
                onClick={() => {
                  timelineStore.setLoadingOlder(true);
                  postToHost({ type: "loadOlder" });
                }}
              >
                {state.loadingOlder
                  ? t("loadingConversation", "Loading…")
                  : t("loadOlder", "Load older messages")}
              </button>
            </div>
          ) : null}
          {state.entries.map((entry) =>
            renderEntry(
              entry,
              state.ttsEnabled,
              state.ttsMessageId,
              state.ttsState,
              state.themeVersion
            )
          )}
        </div>
      </div>
      <ImageLightbox src={state.lightboxSrc} alt={state.lightboxAlt} />
    </>
  );
}
