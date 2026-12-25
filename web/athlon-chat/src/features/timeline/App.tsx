import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import { timelineStore } from "./timelineStore";
import { composerStore, type ComposerStateSnapshot } from "../composer/composerStore";
import { layoutStore } from "../shell/layoutStore";
import { postToHost } from "../../protocol/bridge";
import { ipcClient } from "../../protocol/ipc";
import {
  type SubagentEntry,
  type TimelineEntry,
  type TurnActivityEntry,
  type TurnActivityItem,
} from "../../protocol/types";
import { calendarDayKey, formatDayLabel, t } from "../../utils/i18n";
import { shouldShowEmptyComposerHero } from "./sessionTitle";
import { UserMessageRow } from "./UserMessageRow";
import { AssistantMessageRow } from "./AssistantMessageRow";
import { TurnActivityCard } from "./TurnActivityCard";
import { ThinkingIndicator } from "./ThinkingIndicator";
import { FilesChangedCard } from "./FilesChangedCard";
import { ToolCallCard } from "./ToolCallCard";
import { PlanClarifyCard, PlanReadyCard } from "./PlanCards";
import { CompactionCard } from "./CompactionCard";
import { ImageLightbox } from "./ImageLightbox";
import { ChatLoopChrome } from "./ChatLoopChrome";
import { ComposerDock } from "../composer/ComposerDock";
import { ChatHeader } from "../shell/ChatHeader";
import { StatusFooter } from "./StatusFooter";
import {
  QuestionRail,
  buildQuestionRailItems,
  conversationMessageCount,
} from "./QuestionRail";

/** Turn-scoped Expand all: generation bumps force every fold in the turn to sync. */
export type TurnExpandCommand = { generation: number; expand: boolean };

/** True when the timeline already shows a live thinking/working affordance. */
function hasLiveWorkingIndicator(entries: TimelineEntry[]): boolean {
  for (let i = entries.length - 1; i >= 0; i--) {
    const entry = entries[i];
    if (entry.kind === "user" || entry.kind === "compaction") break;
    if (entry.kind === "assistant" && entry.streaming) return true;
    if (entry.kind === "turnActivity") {
      const hasTools = entry.items.some((item) => item.kind !== "thought");
      const hasLive = entry.items.some(
        (item) =>
          item.status === "running" ||
          item.status === "preparing" ||
          (item.kind === "subagent" && item.phase === "running")
      );
      if (!hasTools || hasLive || entry.thoughtCount === 0) return true;
      break;
    }
    if (entry.kind === "toolCall" && entry.status === "running") return true;
  }
  return false;
}

function mergeActivityItems(
  base: TurnActivityItem[],
  incoming: TurnActivityItem[]
): TurnActivityItem[] {
  const result = [...base];
  const indexByToolCallId = new Map<string, number>();
  result.forEach((item, idx) => {
    if (item.toolCallId) indexByToolCallId.set(item.toolCallId, idx);
  });

  for (const item of incoming) {
    if (item.toolCallId && indexByToolCallId.has(item.toolCallId)) {
      const idx = indexByToolCallId.get(item.toolCallId)!;
      result[idx] = mergeActivityItem(result[idx], item);
    } else {
      if (item.toolCallId) indexByToolCallId.set(item.toolCallId, result.length);
      result.push(item);
    }
  }
  return result;
}

function mergeActivityItem(prev: TurnActivityItem, item: TurnActivityItem): TurnActivityItem {
  return {
    ...item,
    body: item.body || prev.body,
    kind: prev.kind === "subagent" || item.kind === "subagent" ? "subagent" : item.kind,
    subagentTitle: item.subagentTitle || prev.subagentTitle,
    subagentRole: item.subagentRole || prev.subagentRole,
    activityVerb: item.activityVerb ?? prev.activityVerb,
    activityDetail: item.activityDetail ?? prev.activityDetail,
    exploredFileCount: item.exploredFileCount ?? prev.exploredFileCount,
    phase: item.phase || prev.phase,
  };
}

function subagentToItem(entry: SubagentEntry): TurnActivityItem {
  return {
    kind: "subagent",
    verb: entry.role,
    detail: entry.title,
    toolCallId: entry.toolCallId,
    status:
      entry.phase === "failed"
        ? "failed"
        : entry.phase === "cancelled"
          ? "cancelled"
          : entry.phase === "running"
            ? "running"
            : "succeeded",
    subagentTitle: entry.title,
    subagentRole: entry.role,
    activityVerb: entry.activityVerb,
    activityDetail: entry.activityDetail,
    exploredFileCount: entry.exploredFileCount,
    phase: entry.phase,
  };
}

function nestSubagents(items: TurnActivityItem[], subs: SubagentEntry[]): TurnActivityItem[] {
  return mergeActivityItems(items, subs.map(subagentToItem));
}

function activityShell(subs: SubagentEntry[], turnKey: string, showExpandAll: boolean): TurnActivityEntry {
  return {
    kind: "turnActivity",
    key: `activity:subagent:${subs[0]?.toolCallId || "card"}`,
    seq: subs[0]?.seq ?? 0,
    items: nestSubagents([], subs),
    editedFileCount: 0,
    exploredFileCount: 0,
    searchCount: 0,
    commandCount: 0,
    thoughtCount: 0,
    totalAdded: 0,
    totalRemoved: 0,
    durationMs: 0,
    upsert: subs.some((entry) => entry.phase === "running"),
    turnKey,
    showExpandAll,
  };
}

/**
 * First index in the already-emitted list where an entry of `seq` belongs. Entries are appended
 * in the order the host emitted them, which is already sorted except for a synthesized fold that
 * may belong above bubbles emitted before its subagents arrived.
 */
function findInsertIndex(entries: TimelineEntry[], seq: number): number {
  for (let i = entries.length - 1; i >= 0; i--) {
    if (entries[i].seq <= seq) return i + 1;
  }
  return 0;
}

/**
 * Keeps interleaved TURN_ACTIVITY folds (narration ↔ tools) within a turn. Only nests
 * subagent cards into the nearest activity fold and marks the first fold for Expand all.
 */
export function consolidateTurnActivities(entries: TimelineEntry[]): TimelineEntry[] {
  const out: TimelineEntry[] = [];
  let latestTurnActivityIndex = -1;
  let turnHasActivity = false;
  let turnKey = "turn:0";
  let turnSerial = 0;
  let pendingSubagents: SubagentEntry[] = [];

  const beginTurn = (anchor: string) => {
    turnSerial += 1;
    turnKey = `turn:${turnSerial}:${anchor}`;
    turnHasActivity = false;
    latestTurnActivityIndex = -1;
  };

  const flushPending = () => {
    if (pendingSubagents.length === 0) return;
    if (latestTurnActivityIndex === -1) {
      const showExpandAll = !turnHasActivity;
      // The synthesized fold must sit where its first subagent actually sorts, not at the tail:
      // appending it stamped the card with the subagent's seq while leaving it below bubbles that
      // had already been emitted, so a later fold appeared between two replies.
      const shell = activityShell(pendingSubagents, turnKey, showExpandAll);
      const insertAt = findInsertIndex(out, shell.seq);
      out.splice(insertAt, 0, shell);
      latestTurnActivityIndex = insertAt;
      turnHasActivity = true;
    } else {
      const prev = out[latestTurnActivityIndex] as TurnActivityEntry;
      out[latestTurnActivityIndex] = {
        ...prev,
        items: nestSubagents(prev.items, pendingSubagents),
        upsert: prev.upsert || pendingSubagents.some((entry) => entry.phase === "running"),
      };
    }
    pendingSubagents = [];
  };

  for (const entry of entries) {
    if (entry.kind === "user" || entry.kind === "compaction") {
      flushPending();
      beginTurn(entry.key);
      out.push(entry);
      continue;
    }

    if (entry.kind === "subagent") {
      pendingSubagents.push(entry);
      continue;
    }

    if (entry.kind === "turnActivity") {
      const showExpandAll = !turnHasActivity;
      // Alma-style: Expand/Collapse all sits on the user-message rail, not above the fold.
      let expandOnUser = false;
      if (showExpandAll && turnKey) {
        for (let i = out.length - 1; i >= 0; i--) {
          const prev = out[i];
          if (prev.kind === "user") {
            out[i] = { ...prev, turnKey, showExpandAll: true };
            expandOnUser = true;
            break;
          }
          if (prev.kind === "compaction") break;
        }
      }
      latestTurnActivityIndex = out.length;
      out.push({
        ...entry,
        turnKey,
        showExpandAll: showExpandAll && !expandOnUser,
      });
      turnHasActivity = true;
      flushPending();
      continue;
    }

    flushPending();
    out.push(entry);
  }

  flushPending();
  return out;
}

/**
 * Per-turn-key callback cache for the `onToggleTurnExpand` prop.
 *
 * The rows are `memo` components, but `renderEntry` runs on every timeline state change
 * (streaming token, tool output delta, scroll request…). Creating a fresh arrow function for
 * each row on every render defeats the memo and re-renders the whole transcript. Caching one
 * function per (turnKey, dispatcher) keeps the prop identity stable for as long as the
 * dispatcher itself is stable.
 */
type TurnExpandDispatcher = (turnKey: string, expand: boolean) => void;
let expandDispatcher: TurnExpandDispatcher | null = null;
const expandCallbacks = new Map<string, (expand: boolean) => void>();

function stableExpandCallback(
  turnKey: string,
  dispatcher: TurnExpandDispatcher
): (expand: boolean) => void {
  if (dispatcher !== expandDispatcher) {
    expandDispatcher = dispatcher;
    expandCallbacks.clear();
  }
  let cb = expandCallbacks.get(turnKey);
  if (!cb) {
    cb = (expand: boolean) => dispatcher(turnKey, expand);
    expandCallbacks.set(turnKey, cb);
  }
  return cb;
}

function dayDividerBefore(entries: TimelineEntry[], index: number): string {
  const entry = entries[index];
  if (!entry || entry.kind !== "user") return "";
  const key = calendarDayKey(entry.startedAt);
  if (!key) return "";
  for (let i = index - 1; i >= 0; i--) {
    const prev = entries[i];
    if (prev.kind !== "user") continue;
    return calendarDayKey(prev.startedAt) === key ? "" : formatDayLabel(entry.startedAt);
  }
  return formatDayLabel(entry.startedAt);
}

function renderEntry(
  entry: TimelineEntry,
  ttsEnabled: boolean,
  ttsMessageId: string | null,
  ttsState: "idle" | "playing" | "error",
  themeVersion: number,
  turnExpand: Record<string, TurnExpandCommand>,
  onToggleTurnExpand: (turnKey: string, expand: boolean) => void
) {
  switch (entry.kind) {
    case "user":
      return (
        <UserMessageRow
          key={entry.key}
          entry={entry}
          turnExpand={entry.turnKey ? turnExpand[entry.turnKey] : undefined}
          onToggleTurnExpand={
            entry.turnKey && entry.showExpandAll
              ? stableExpandCallback(entry.turnKey, onToggleTurnExpand)
              : undefined
          }
        />
      );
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
      return (
        <TurnActivityCard
          key={entry.key}
          entry={entry}
          turnExpand={entry.turnKey ? turnExpand[entry.turnKey] : undefined}
          onToggleTurnExpand={
            entry.turnKey ? stableExpandCallback(entry.turnKey, onToggleTurnExpand) : undefined
          }
        />
      );
    case "filesChanged":
      return <FilesChangedCard key={entry.key} entry={entry} />;
    case "toolCall":
      return <ToolCallCard key={entry.key} entry={entry} themeVersion={themeVersion} />;
    case "subagent":
      return null;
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
  const layoutState = useSyncExternalStore(
    layoutStore.subscribe,
    layoutStore.getSnapshot,
    layoutStore.getSnapshot
  );
  const composerState = useSyncExternalStore(
    composerStore.subscribe,
    composerStore.getSnapshot,
    composerStore.getSnapshot
  );
  const scrollRef = useRef<HTMLDivElement>(null);
  const pinnedToBottomRef = useRef(true);
  const shownSessionRef = useRef<string | null>(null);
  const [sessionEnter, setSessionEnter] = useState(false);
  const [turnExpand, setTurnExpand] = useState<Record<string, TurnExpandCommand>>({});
  const displayEntries = useMemo(
    () => consolidateTurnActivities(state.entries),
    [state.entries]
  );
  const questionRailItems = useMemo(
    () => buildQuestionRailItems(displayEntries),
    [displayEntries]
  );
  const railMessageCount = useMemo(
    () => conversationMessageCount(displayEntries),
    [displayEntries]
  );
  const onToggleTurnExpand = useCallback((turnKey: string, expand: boolean) => {
    setTurnExpand((prev) => ({
      ...prev,
      [turnKey]: {
        generation: (prev[turnKey]?.generation ?? 0) + 1,
        expand,
      },
    }));
  }, []);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<ComposerStateSnapshot>>("composer.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          composerStore.applyPatch(1, snap);
        }
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    const nextId = state.sessionId;
    if (!nextId) return;
    if (shownSessionRef.current && shownSessionRef.current !== nextId) {
      setSessionEnter(true);
      const timer = window.setTimeout(() => setSessionEnter(false), 140);
      shownSessionRef.current = nextId;
      return () => window.clearTimeout(timer);
    }
    shownSessionRef.current = nextId;
  }, [state.sessionId]);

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

  // Centered empty-hero for New Chat / untitled empties. Clear-context keeps a real
  // session title so the composer stays docked at the bottom.
  const isEmptyWithComposer =
    composerState.enabled &&
    displayEntries.length === 0 &&
    shouldShowEmptyComposerHero(
      composerState.hasChatMessages,
      composerState.currentSessionTitle
    );

  return (
    <div className={`chat-shell${isEmptyWithComposer ? " is-empty-shell" : ""}`}>
      <ChatHeader composer={composerState} layout={layoutState} />
      <div className={`chat-shell-body${isEmptyWithComposer ? " is-empty-shell" : ""}`}>
        {!isEmptyWithComposer ? (
          <div className={`chat-scroll-host${sessionEnter ? " is-session-enter" : ""}`}>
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
                {displayEntries.map((entry, index) => {
                  const dayLabel = dayDividerBefore(displayEntries, index);
                  const row = renderEntry(
                    entry,
                    state.ttsEnabled,
                    state.ttsMessageId,
                    state.ttsState,
                    state.themeVersion,
                    turnExpand,
                    onToggleTurnExpand
                  );
                  if (!dayLabel) return row;
                  return (
                    <div key={`day-wrap:${entry.key}`} className="chat-day-group">
                      <div className="chat-day-divider">{dayLabel}</div>
                      {row}
                    </div>
                  );
                })}
                {composerState.isBusy && !hasLiveWorkingIndicator(displayEntries) ? (
                  <ThinkingIndicator />
                ) : null}
              </div>
            </div>
            <ChatLoopChrome
              scrollRef={scrollRef}
              sessionId={state.sessionId}
              entryCount={displayEntries.length}
            />
            <QuestionRail
              items={questionRailItems}
              messageCount={railMessageCount}
              scrollRef={scrollRef}
            />
          </div>
        ) : null}
        <ComposerDock state={composerState} workspaceMaximized={layoutState.workspaceMaximized} />
      </div>
      <StatusFooter state={composerState} />
      <ImageLightbox src={state.lightboxSrc} alt={state.lightboxAlt} />
    </div>
  );
}
