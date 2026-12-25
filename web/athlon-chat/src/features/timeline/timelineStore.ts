import {
  AguiEvent,
  AssistantEntry,
  CompactionEntry,
  FilesChangedEntry,
  HostWebMessageCommand,
  PlanClarifyEntry,
  PlanReadyEntry,
  SubagentEntry,
  TimelineEntry,
  TimelineState,
  ToolCallEntry,
  TtsPlaybackState,
  TurnActivityEntry,
  UserEntry,
  resolveEventMarkdown,
} from "../../protocol/types";
import {
  rememberSessionSnapshot,
  snapshotMatchesRevision,
  takeSessionSnapshot,
  type SessionSnapshot,
} from "./timelineSessionSnapshots";

/** Matches host TimelineOrderPolicy turn band so live + replay seq share one namespace. */
const TURN_BAND = 1_000_000;
const BLOCK_OFFSET = 2_000;

type Listener = () => void;

/** Rewrites an entry's `seq` without widening the discriminated `TimelineEntry` union. */
function withSeq(entry: TimelineEntry, seq: number): TimelineEntry {
  return { ...entry, seq } as TimelineEntry;
}

class TimelineStore {
  private entriesMap = new Map<string, TimelineEntry>();
  private snapshots = new Map<string, SessionSnapshot>();
  private listeners = new Set<Listener>();

  private liveTurn = 0;
  private liveContentOrdinal = 0;
  /** Highest seq committed so far; live fallbacks must not land before it. */
  private maxSeq = 0;
  private batchDepth = 0;
  private dirty = false;
  private replayStartAt = 0;
  private currentSessionId: string | null = null;
  private renderedRevision: string | null = null;
  private currentScrollTop = 0;
  /**
   * Incoming replay for a different session is buffered until the last shard so the
   * previous transcript stays on screen instead of flashing empty / half-built.
   */
  private replayHold: { sessionId: string | null; events: AguiEvent[] } | null = null;
  /**
   * True while older history is being merged in. Those events are already numbered by the host,
   * so they must not advance the live turn counters (a hydrated page would otherwise inflate
   * `liveTurn` by one per historical user message and skew every later fallback band).
   */
  private applyingHistory = false;
  /**
   * Live `"event"` commands may carry a host seq numbered on a shorter window than the rows
   * currently on screen (session snapshot restore after prepend, or a mid-turn tail page).
   * New keys must not sort into that older seq space.
   */
  private applyingLiveEvent = false;

  private state: TimelineState = {
    entries: [],
    hasOlderMessages: false,
    loadingOlder: false,
    ttsEnabled: Boolean(
      typeof window !== "undefined" &&
        (window as unknown as { __chatTts?: { enabled?: boolean } }).__chatTts?.enabled
    ),
    ttsMessageId: null,
    ttsState: "idle",
    lightboxSrc: null,
    lightboxAlt: "",
    i18nVersion: 0,
    themeVersion: 0,
    scrollRequestCount: 0,
    forceScroll: false,
    pendingScrollTop: null,
    sessionId: null,
  };

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): TimelineState => this.state;

  setCurrentScrollTop(scrollTop: number) {
    this.currentScrollTop = Math.max(0, scrollTop);
  }

  consumePendingScrollTop() {
    if (this.state.pendingScrollTop !== null) {
      this.state = { ...this.state, pendingScrollTop: null };
    }
  }

  requestScrollToBottom(force = false) {
    this.state = {
      ...this.state,
      scrollRequestCount: this.state.scrollRequestCount + 1,
      forceScroll: force,
    };
    this.emit();
  }

  openLightbox(src: string, alt = "") {
    this.state = { ...this.state, lightboxSrc: src, lightboxAlt: alt };
    this.emit();
  }

  closeLightbox() {
    if (!this.state.lightboxSrc) return;
    this.state = { ...this.state, lightboxSrc: null, lightboxAlt: "" };
    this.emit();
  }

  setLoadingOlder(loading: boolean) {
    if (this.state.loadingOlder === loading) return;
    this.state = { ...this.state, loadingOlder: loading };
    this.emit();
  }

  bumpI18n() {
    this.state = { ...this.state, i18nVersion: this.state.i18nVersion + 1 };
    this.emit();
  }

  bumpTheme() {
    this.state = { ...this.state, themeVersion: this.state.themeVersion + 1 };
    this.emit();
  }

  syncTtsConfig(enabled: boolean) {
    this.state = {
      ...this.state,
      ttsEnabled: enabled,
      ttsMessageId: enabled ? this.state.ttsMessageId : null,
      ttsState: enabled ? this.state.ttsState : "idle",
    };
    this.emit();
  }

  applyTtsState(messageId: string | null, rawState: string | undefined) {
    let nextState: TtsPlaybackState = "idle";
    if (rawState === "playing" || rawState === "started") {
      nextState = "playing";
    } else if (rawState === "error" || rawState === "failed") {
      nextState = "error";
    }
    this.state = {
      ...this.state,
      ttsMessageId: nextState === "idle" ? null : messageId,
      ttsState: nextState,
    };
    this.emit();
  }

  setHistoryAvailability(hasOlderMessages: boolean) {
    this.state = {
      ...this.state,
      hasOlderMessages,
      loadingOlder: false,
    };
    this.emit();
  }

  applyToolDetail(messageId?: string, toolCallId?: string, body?: string) {
    if (!body && body !== "") return;
    let changed = false;
    for (const [key, entry] of this.entriesMap.entries()) {
      if (entry.kind !== "turnActivity") continue;
      let hit = false;
      const nextItems = entry.items.map((item) => {
        const matchesTool = toolCallId && item.toolCallId === toolCallId;
        const matchesMsg = messageId && item.messageId === messageId;
        if (matchesTool || matchesMsg) {
          hit = true;
          return { ...item, body };
        }
        return item;
      });
      if (hit) {
        this.entriesMap.set(key, { ...entry, items: nextItems });
        changed = true;
      }
    }
    if (changed) {
      this.commitEntries(false);
    }
  }

  beginBatch() {
    this.batchDepth++;
  }

  endBatch(shouldScroll = true) {
    this.batchDepth = Math.max(0, this.batchDepth - 1);
    if (this.batchDepth === 0 && this.dirty) {
      this.dirty = false;
      this.commitEntries(shouldScroll);
    }
  }

  private shouldHoldIncomingReplay(sessionId?: string): boolean {
    return Boolean(
      sessionId &&
        this.state.sessionId &&
        sessionId !== this.state.sessionId &&
        this.state.entries.length > 0
    );
  }

  private bufferReplayHold(
    sessionId: string | undefined,
    events: AguiEvent[] | undefined,
    complete: boolean
  ) {
    if (!this.replayHold || (sessionId && this.replayHold.sessionId && sessionId !== this.replayHold.sessionId)) {
      this.replayHold = { sessionId: sessionId || this.currentSessionId, events: [] };
    }
    if (events && events.length > 0) {
      this.replayHold.events.push(...events);
    }
    if (complete) {
      const held = this.replayHold;
      this.replayHold = null;
      if (held.sessionId) this.currentSessionId = held.sessionId;
      this.applyReplayEvents(held.events);
    }
  }

  private applyReplayEvents(events: AguiEvent[] | undefined) {
    this.beginBatch();
    // Authoritative: replace the whole timeline. An empty event list still means
    // "this is the full transcript" (clear-context / new chat), so always reset
    // first — otherwise a host empty-replay leaves the previous session on screen.
    this.resetTimeline();
    for (const ev of events || []) {
      this.handleEvent(ev);
    }
    this.endBatch(true);
  }

  resetTimeline() {
    this.entriesMap.clear();
    this.liveTurn = 0;
    this.liveContentOrdinal = 0;
    this.maxSeq = 0;
    this.renderedRevision = null;
    this.state = {
      ...this.state,
      entries: [],
      hasOlderMessages: false,
      loadingOlder: false,
      pendingScrollTop: null,
    };
    this.markDirty(false);
  }

  saveCurrentSnapshot() {
    if (!this.currentSessionId) return;
    rememberSessionSnapshot(this.snapshots, this.currentSessionId, {
      revision: this.renderedRevision ?? "",
      entries: new Map(this.entriesMap),
      liveTurn: this.liveTurn,
      liveContentOrdinal: this.liveContentOrdinal,
      maxSeq: this.maxSeq,
      scrollTop: this.currentScrollTop,
    });
  }

  switchSession(sessionId?: string, revision?: string): boolean {
    this.replayHold = null;
    this.saveCurrentSnapshot();
    if (!sessionId) return false;
    const snap = takeSessionSnapshot(this.snapshots, sessionId);
    if (!snap || !snapshotMatchesRevision(snap, revision)) {
      this.currentSessionId = sessionId;
      this.renderedRevision = null;
      return false;
    }

    this.currentSessionId = sessionId;
    this.renderedRevision = snap.revision || null;
    this.entriesMap = new Map(snap.entries);
    this.liveTurn = snap.liveTurn;
    this.liveContentOrdinal = snap.liveContentOrdinal;
    this.maxSeq = snap.maxSeq ?? this.computeMaxSeqFromEntries();
    this.state = {
      ...this.state,
      entries: this.sortedEntries(),
      sessionId,
      pendingScrollTop: snap.scrollTop,
    };
    this.emit();
    return true;
  }

  invalidateSession(sessionId?: string) {
    if (!sessionId) return;
    this.snapshots.delete(sessionId);
    if (this.currentSessionId === sessionId) {
      this.renderedRevision = null;
    }
  }

  handleCommand(command: HostWebMessageCommand, post: (payload: Record<string, unknown>) => void) {
    if (!command || typeof command !== "object") return;

    switch (command.command) {
      case "replay": {
        if (this.replayStartAt === 0) this.replayStartAt = performance.now();
        if (command.sessionId) {
          if (this.currentSessionId && this.currentSessionId !== command.sessionId) {
            this.saveCurrentSnapshot();
          }
          this.currentSessionId = command.sessionId;
        }
        if (this.shouldHoldIncomingReplay(command.sessionId) || this.replayHold) {
          this.bufferReplayHold(command.sessionId, command.events, Boolean(command.replayComplete));
          break;
        }
        this.applyReplayEvents(command.events);
        break;
      }
      case "append": {
        if (this.replayHold) {
          this.bufferReplayHold(this.replayHold.sessionId || undefined, command.events, Boolean(command.replayComplete));
          break;
        }
        this.beginBatch();
        for (const ev of command.events || []) {
          this.handleEvent(ev);
        }
        this.endBatch(true);
        break;
      }
      case "prepend": {
        this.beginBatch();
        // Move the rows already on screen out of the way first: the older page is numbered from
        // band 0, so the page's band count is exactly how far everything else has to rise.
        this.shiftTurnBands(command.turnShift);
        this.applyingHistory = true;
        try {
          for (const ev of command.events || []) {
            this.handleEvent(ev);
          }
        } finally {
          this.applyingHistory = false;
        }
        // Prepend lifts seqs and adds rows the first-page replay revision does not describe.
        // Drop the snapshot so a later session switch cannot restore this shifted tree against
        // the original page revision, which would make the next live bubble sort into history.
        if (this.currentSessionId) {
          this.snapshots.delete(this.currentSessionId);
        }
        this.renderedRevision = null;
        if (typeof command.hasOlderMessages === "boolean") {
          this.state = {
            ...this.state,
            hasOlderMessages: command.hasOlderMessages,
            loadingOlder: false,
          };
        }
        this.endBatch(false);
        break;
      }
      case "event": {
        this.beginBatch();
        this.applyingLiveEvent = true;
        try {
          for (const ev of command.events || []) {
            this.handleEvent(ev);
          }
        } finally {
          this.applyingLiveEvent = false;
        }
        this.endBatch(true);
        break;
      }
      case "historyAvailability": {
        this.setHistoryAvailability(Boolean(command.hasOlderMessages));
        break;
      }
      case "ttsState": {
        this.applyTtsState(command.messageId || null, command.state);
        break;
      }
      case "toolDetail": {
        this.applyToolDetail(command.messageId, command.toolCallId, command.body);
        break;
      }
      case "switchSession": {
        const restored = this.switchSession(command.sessionId, command.revision);
        post({
          type: restored ? "snapshotRestored" : "snapshotMiss",
          sessionId: command.sessionId,
          renderGeneration: Number.isInteger(command.renderGeneration)
            ? command.renderGeneration
            : null,
        });
        break;
      }
      case "invalidateSession": {
        this.invalidateSession(command.sessionId);
        break;
      }
      case "reset": {
        this.replayHold = null;
        this.beginBatch();
        this.resetTimeline();
        this.endBatch(false);
        break;
      }
    }

    if (command.replayComplete && Number.isInteger(command.renderGeneration)) {
      this.renderedRevision = command.revision || null;
      const renderMs =
        this.replayStartAt > 0 ? Math.max(0, Math.round(performance.now() - this.replayStartAt)) : 0;
      this.replayStartAt = 0;
      post({
        type: "replayComplete",
        renderGeneration: command.renderGeneration,
        renderMs,
      });
    }
  }

  handleEvent(event: AguiEvent) {
    if (!event || !event.type) return;
    switch (event.type) {
      case "RESET_TIMELINE":
        this.resetTimeline();
        break;

      case "USER_MESSAGE": {
        // Hydrated history is not a live turn: counting it would push every later live fallback
        // band far past the rows on screen.
        if (!this.applyingHistory) {
          this.liveTurn++;
          this.liveContentOrdinal = 0;
        }
        const messageId = event.messageId || `user-${this.liveTurn}`;
        const key = `msg:${messageId}`;
        // Replay assigns User(0), User(2), … — even segment indices. liveTurn is 1-based.
        const userTurnIndex = Math.max(0, (this.liveTurn - 1) * 2);
        const band = userTurnIndex * TURN_BAND;
        // After a policy-banded replay, never insert the next user before prior-turn content/files.
        const fallback = this.maxSeq > 0 ? Math.max(band, this.maxSeq + 1) : band;
        const seq = this.resolveEntrySeq(key, event.seq, fallback);
        const entry: UserEntry = {
          kind: "user",
          key,
          seq,
          messageId,
          text: event.text ?? event.content ?? "",
          images: event.images || [],
          startedAt: event.startedAt || null,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "ASSISTANT_STREAM_TEXT": {
        const messageId = event.messageId || `assistant-${this.liveTurn}-${this.liveContentOrdinal}`;
        const key = `msg:${messageId}`;
        const existing = this.entriesMap.get(key);
        if (existing && existing.kind === "assistant" && !existing.streaming) {
          // Ignore late stream text after finalize
          break;
        }
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: AssistantEntry = {
          kind: "assistant",
          key,
          seq,
          messageId,
          markdown: event.text ?? "",
          streaming: true,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "STATIC_ASSISTANT_HTML": {
        const messageId = event.messageId || `assistant-${this.liveTurn}-${this.liveContentOrdinal}`;
        const key = `msg:${messageId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const markdown = resolveEventMarkdown(event) || (existing?.kind === "assistant" ? existing.markdown : "");
        const entry: AssistantEntry = {
          kind: "assistant",
          key,
          seq,
          messageId,
          markdown,
          streaming: event.streaming === true,
          responseDurationMs: event.streaming ? null : event.responseDurationMs ?? null,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "TEXT_MESSAGE_START":
      case "TEXT_MESSAGE_CONTENT":
      case "TEXT_MESSAGE_END":
      case "REASONING_MESSAGE_START":
      case "REASONING_MESSAGE_CONTENT":
      case "REASONING_MESSAGE_END":
      case "RUN_STARTED":
        // Live body arrives via ASSISTANT_STREAM_TEXT; reasoning folds into TURN_ACTIVITY.
        break;

      case "TURN_ACTIVITY": {
        const items = event.items || [];
        if (
          !items.length &&
          !(
            event.exploredFileCount ||
            event.searchCount ||
            event.commandCount ||
            event.thoughtCount
          )
        ) {
          break;
        }
        const key = event.entryId || `activity:${this.liveTurn}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        // Preserve hydrated bodies on upsert if new item omits body
        const mergedItems =
          existing && existing.kind === "turnActivity"
            ? items.map((item) => {
                if (item.body) return item;
                const prev = existing.items.find(
                  (p) =>
                    (item.toolCallId && p.toolCallId === item.toolCallId) ||
                    (item.messageId && p.messageId === item.messageId)
                );
                return prev && prev.body ? { ...item, body: prev.body } : item;
              })
            : items;
        const entry: TurnActivityEntry = {
          kind: "turnActivity",
          key,
          seq,
          items: mergedItems,
          editedFileCount: event.editedFileCount || 0,
          exploredFileCount: event.exploredFileCount || 0,
          searchCount: event.searchCount || 0,
          commandCount: event.commandCount || 0,
          thoughtCount: event.thoughtCount || 0,
          totalAdded: event.totalAdded || 0,
          totalRemoved: event.totalRemoved || 0,
          durationMs: event.durationMs || 0,
          upsert: event.upsert === true,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "TURN_ACTIVITY_OUTPUT": {
        const toolCallId = event.toolCallId;
        const delta = event.delta || "";
        if (!toolCallId || !delta) break;
        let updated = false;
        for (const [key, entry] of this.entriesMap.entries()) {
          if (entry.kind !== "turnActivity") continue;
          let hit = false;
          const nextItems = entry.items.map((item) => {
            if (item.toolCallId === toolCallId) {
              hit = true;
              return { ...item, body: (item.body || "") + delta };
            }
            return item;
          });
          if (hit) {
            this.entriesMap.set(key, { ...entry, items: nextItems });
            updated = true;
          }
        }
        if (updated) this.markDirty(true);
        break;
      }

      case "FILES_CHANGED": {
        const files = event.files || [];
        if (!files.length) break;
        const key = event.entryId || `files:${this.liveTurn}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: FilesChangedEntry = {
          kind: "filesChanged",
          key,
          seq,
          files,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "TOOL_CALL_START": {
        const toolName = event.toolCallName || event.toolName || "tool";
        if (toolName === "ask_plan_clarification" || toolName === "publish_plan") break;
        const toolCallId = event.toolCallId || `tool-${Date.now()}`;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: ToolCallEntry = {
          kind: "toolCall",
          key,
          seq,
          toolCallId,
          toolName,
          args: existing?.kind === "toolCall" ? existing.args : "",
          output: existing?.kind === "toolCall" ? existing.output : "",
          resultMarkdown: existing?.kind === "toolCall" ? existing.resultMarkdown : "",
          images: existing?.kind === "toolCall" ? existing.images : [],
          status: "running",
          awaitingApproval: false,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "TOOL_CALL_ARGS": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        if (existing && existing.kind === "toolCall") {
          this.entriesMap.set(key, {
            ...existing,
            args: existing.args + (event.delta || ""),
          });
          this.markDirty(false);
        }
        break;
      }

      case "TOOL_CALL_OUTPUT": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        if (existing && existing.kind === "toolCall") {
          this.entriesMap.set(key, {
            ...existing,
            output: existing.output + (event.delta || ""),
          });
          this.markDirty(true);
        }
        break;
      }

      case "TOOL_CALL_RESULT": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        const status = event.status === "failed" ? "failed" : "success";
        if (existing && existing.kind === "toolCall") {
          this.entriesMap.set(key, {
            ...existing,
            status,
            resultMarkdown: resolveEventMarkdown(event) || existing.resultMarkdown,
            images: event.images || existing.images,
          });
          this.markDirty(true);
        }
        break;
      }

      case "TOOL_APPROVAL_REQUEST": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const base: ToolCallEntry =
          existing && existing.kind === "toolCall"
            ? existing
            : {
                kind: "toolCall",
                key,
                seq,
                toolCallId,
                toolName: event.toolName || event.toolCallName || "tool",
                args: event.arguments || "",
                output: "",
                resultMarkdown: "",
                images: [],
                status: "running",
                awaitingApproval: true,
              };
        this.entriesMap.set(key, {
          ...base,
          awaitingApproval: true,
          approvalArgs: event.arguments || base.args,
          args: event.arguments || base.args,
        });
        this.markDirty(true);
        break;
      }

      case "TOOL_APPROVAL_RESOLVED": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = `tool:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        if (existing && existing.kind === "toolCall") {
          this.entriesMap.set(key, {
            ...existing,
            awaitingApproval: false,
            approvalDecision: event.approved ? "approved" : "denied",
            status: event.approved ? "success" : "failed",
          });
          this.markDirty(true);
        }
        break;
      }

      case "COMPACTION_CHECKPOINT": {
        const id = event.id || "compaction";
        const key = `compaction:${id}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: CompactionEntry = {
          kind: "compaction",
          key,
          seq,
          id,
          messageId: event.messageId || id,
          title: event.title || "",
          summary: event.summary || "",
          header: event.header || "",
          detail: event.detail || "",
          detailsLabel: event.detailsLabel || "",
          status: event.running ? "running" : event.status || "succeeded",
          running: Boolean(event.running),
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "PLAN_CLARIFY_REQUEST": {
        if (!event.requestId || !event.questions?.length) break;
        const key = `plan-clarify:${event.requestId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: PlanClarifyEntry = {
          kind: "planClarify",
          key,
          seq,
          requestId: event.requestId,
          questions: event.questions,
          resolved: false,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "PLAN_CLARIFY_RESOLVED": {
        if (!event.requestId) break;
        const key = `plan-clarify:${event.requestId}`;
        const existing = this.entriesMap.get(key);
        if (existing && existing.kind === "planClarify") {
          this.entriesMap.set(key, {
            ...existing,
            resolved: true,
            answers: event.answers,
            notes: event.notes,
          });
          this.markDirty(true);
        }
        break;
      }

      case "SUBAGENT_CARD": {
        const toolCallId = event.toolCallId;
        if (!toolCallId) break;
        const key = event.entryId || `subagent:${toolCallId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const previous = existing?.kind === "subagent" ? existing : undefined;
        const entry: SubagentEntry = {
          kind: "subagent",
          key,
          seq,
          toolCallId,
          title: event.title || previous?.title || "",
          role: event.role || previous?.role || "",
          activityVerb: event.activityVerb ?? previous?.activityVerb ?? null,
          activityDetail: event.activityDetail ?? previous?.activityDetail ?? null,
          exploredFileCount: event.exploredFileCount ?? previous?.exploredFileCount ?? 0,
          phase: event.phase || previous?.phase || "running",
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "PLAN_READY": {
        const runId = event.runId || "plan";
        const key = `plan:${runId}`;
        const existing = this.entriesMap.get(key);
        const seq = this.resolveEntrySeq(key, event.seq, existing ? existing.seq : this.nextLiveSeq());
        const entry: PlanReadyEntry = {
          kind: "planReady",
          key,
          seq,
          runId,
          title: event.title || "",
          markdown: resolveEventMarkdown(event),
          filePath: event.filePath,
          overview: event.overview || undefined,
          todos: Array.isArray(event.todos)
            ? event.todos
                .filter((t): t is { id: string; content: string } =>
                  Boolean(t && typeof t.id === "string" && typeof t.content === "string")
                )
                .map((t) => ({ id: t.id, content: t.content }))
            : undefined,
          built: Boolean(event.built),
          canAct: event.canAct !== false && !event.built,
        };
        this.entriesMap.set(key, entry);
        this.markDirty(true);
        break;
      }

      case "PLAN_CLEARED": {
        const key = `plan:${event.runId || "plan"}`;
        if (this.entriesMap.delete(key)) {
          this.markDirty(false);
        }
        break;
      }

      case "OVERFLOW_RETRY_SKIPPED": {
        const key = `overflow:${this.liveTurn}:${this.liveContentOrdinal}`;
        const seq = this.resolveEntrySeq(key, event.seq, this.nextLiveSeq());
        this.entriesMap.set(key, {
          kind: "overflowNotice",
          key,
          seq,
          text: event.text || event.summary || "",
        });
        this.markDirty(true);
        break;
      }
    }
  }

  /**
   * Fallback seq for a live entry the host did not label. The band is only a hint: the host owns
   * the real ordinals, so the value must never sort at or before anything already committed.
   * Without the `maxSeq + 1` floor a second content segment could reuse a band a host-published
   * fold already occupies, which sorted the next card between two bubbles.
   */
  private nextLiveSeq(): number {
    this.liveContentOrdinal++;
    // Content segments are odd indices (1, 3, …) between user segments (0, 2, …).
    const contentTurnIndex = Math.max(0, this.liveTurn * 2 - 1);
    const bandSeq = contentTurnIndex * TURN_BAND + BLOCK_OFFSET + this.liveContentOrdinal;
    return this.maxSeq > 0 ? Math.max(bandSeq, this.maxSeq + 1) : bandSeq;
  }

  private resolveSeq(seq: number | null | undefined, fallback: number): number {
    const resolved = typeof seq === "number" && Number.isFinite(seq) ? seq : fallback;
    if (resolved >= this.maxSeq) {
      this.maxSeq = resolved;
    }
    return resolved;
  }

  /**
   * Live upserts keep an existing row's slot. A brand-new live key whose host seq landed in
   * already-rendered history is lifted to the tail so the bubble stays on the timeline.
   */
  private resolveEntrySeq(key: string, seq: number | null | undefined, fallback: number): number {
    const existing = this.entriesMap.get(key);
    if (this.applyingLiveEvent && existing) {
      return existing.seq;
    }

    let resolved = this.resolveSeq(seq, fallback);
    if (this.applyingLiveEvent && !existing && this.maxSeq > 0 && resolved < this.maxSeq) {
      resolved = this.maxSeq + 1;
      this.maxSeq = resolved;
    }
    return resolved;
  }

  private computeMaxSeqFromEntries(): number {
    let max = 0;
    for (const entry of this.entriesMap.values()) {
      if (entry.seq > max) max = entry.seq;
    }
    return max;
  }

  private sortedEntries(): TimelineEntry[] {
    // `seq` is unique by construction; the key tie-break exists so a regression can never turn a
    // tie into a silent dependency on Map insertion order (Array.sort is stable, which is how the
    // prepend bug rendered older rows below the newer ones that already owned the same seq).
    const entries = Array.from(this.entriesMap.values());
    // Fast path for the streaming hot path: `"event"` commands commit a single event per batch,
    // and a live token only appends/fixes an entry at the tail. Walking in insertion order and
    // confirming each seq is strictly greater than the previous one is O(n) and avoids rebuilding
    // the ordering with O(n log n) Array.sort on every token.
    let ascending = true;
    for (let i = 1; i < entries.length; i++) {
      if (entries[i].seq <= entries[i - 1].seq) {
        ascending = false;
        break;
      }
    }
    if (ascending) return entries;
    return entries.sort(
      (a, b) => a.seq - b.seq || (a.key < b.key ? -1 : a.key > b.key ? 1 : 0)
    );
  }

  /**
   * Lifts every rendered entry by `turns` turn bands.
   *
   * A prepend page is projected from band 0 because it is its own window, so the rows already on
   * screen have to move out of the way. Doing it here keeps a single strictly rising sequence that
   * matches a full replay of the widened window — the host numbers its live seqs over the whole
   * displayed list, so without the shift those two numberings disagreed.
   */
  private shiftTurnBands(turns: number | undefined) {
    const bands =
      typeof turns === "number" && Number.isFinite(turns) ? Math.max(0, Math.trunc(turns)) : 0;
    if (bands === 0) return;
    const delta = bands * TURN_BAND;
    for (const entry of this.entriesMap.values()) {
      this.entriesMap.set(entry.key, withSeq(entry, entry.seq + delta));
    }
    if (this.maxSeq > 0) this.maxSeq += delta;
  }

  private markDirty(shouldScroll: boolean) {
    if (this.batchDepth > 0) {
      this.dirty = true;
      return;
    }
    this.commitEntries(shouldScroll);
  }

  private commitEntries(shouldScroll: boolean) {
    this.state = {
      ...this.state,
      entries: this.sortedEntries(),
      sessionId: this.currentSessionId,
      scrollRequestCount: shouldScroll
        ? this.state.scrollRequestCount + 1
        : this.state.scrollRequestCount,
      forceScroll: false,
    };
    this.emit();
  }

  private emit() {
    this.listeners.forEach((listener) => listener());
  }
}

export const timelineStore = new TimelineStore();
export { TimelineStore };
