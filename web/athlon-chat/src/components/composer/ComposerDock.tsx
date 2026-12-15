import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import {
  ArrowUp,
  BookOpen,
  Check,
  ChevronDown,
  Clock,
  FileText,
  Folder,
  ImagePlus,
  Lightbulb,
  Mic,
  MoreHorizontal,
  Plus,
  Square,
  Users,
  X,
} from "lucide-react";
import { type ComposerStateSnapshot, composerStore } from "../../state/composerStore";
import { scheduledSendStore } from "../../state/scheduledSendStore";
import { sidebarStore } from "../../state/sidebarStore";
import { ipcClient } from "../../protocol/ipc";
import { shouldShowEmptyComposerHero } from "../../utils/sessionTitle";
import { ComposerEditor } from "./ComposerEditor";
import {
  DebugActionBar,
  PlanActionBar,
  QuestionBar,
  QueuedTurnsBar,
  TaskPanelBar,
} from "./ComposerActionBars";
import { ScheduleSendModal } from "./ScheduleSendModal";
import { ScheduledSendBanner } from "./ScheduledSendBanner";

const LONG_PRESS_SPEECH_MS = 400;
const MODES = ["Agent", "Plan", "Debug", "Teams", "Ask"] as const;

const REASONING_OPTIONS = [
  {
    id: "off",
    label: "Off",
    description: "No extended thinking",
  },
  {
    id: "low",
    label: "Low",
    description: "Minimal thinking",
  },
  {
    id: "high",
    label: "High",
    description: "Deep reasoning",
  },
  {
    id: "max",
    label: "Max",
    description: "Maximum depth",
  },
] as const;

/** Visual order: Max at top → Off at bottom. */
const REASONING_SLIDER_LEVELS = [...REASONING_OPTIONS].reverse();

function reasoningEffortIndex(effort: string): number {
  const index = REASONING_OPTIONS.findIndex((item) => item.id === effort);
  return index >= 0 ? index : 2;
}

function setReasoningEffort(effort: string) {
  void ipcClient.invoke("composer.setReasoningEffort", { effort }).catch(() => {});
}

export function ComposerDock({ state }: { state: ComposerStateSnapshot }) {
  const [openMenu, setOpenMenu] = useState<
    null | "plus" | "more" | "mode" | "context" | "reasoning"
  >(null);
  const [isDragOver, setIsDragOver] = useState(false);
  const sidebarLabels = useSyncExternalStore(
    sidebarStore.subscribe,
    () => sidebarStore.getSnapshot().labels,
    () => sidebarStore.getSnapshot().labels
  );

  const dockRef = useRef<HTMLDivElement>(null);
  const reasoningMenuRef = useRef<HTMLDivElement>(null);
  const reasoningTrackRef = useRef<HTMLDivElement>(null);
  const reasoningDragRef = useRef(false);
  const pressTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const speechTriggeredRef = useRef(false);
  const sendPressActiveRef = useRef(false);

  useEffect(() => {
    if (!openMenu) return;
    const onDocClick = (e: MouseEvent) => {
      const target = e.target as Node;
      // Reasoning: dismiss on any outside click (effort already persisted on change).
      if (openMenu === "reasoning") {
        if (reasoningMenuRef.current && !reasoningMenuRef.current.contains(target)) {
          setOpenMenu(null);
        }
        return;
      }
      if (dockRef.current && !dockRef.current.contains(target)) {
        setOpenMenu(null);
      }
    };
    document.addEventListener("mousedown", onDocClick);
    return () => document.removeEventListener("mousedown", onDocClick);
  }, [openMenu]);

  useEffect(() => {
    return () => {
      if (pressTimerRef.current) clearTimeout(pressTimerRef.current);
    };
  }, []);

  if (!state.enabled) {
    return null;
  }

  // Centered hero for New Chat / untitled empties. Clear-context keeps a real title → stay docked.
  const isEmpty = shouldShowEmptyComposerHero(state.hasChatMessages, state.currentSessionTitle);
  const selectedKnowledge = state.knowledgeCollections.filter((k) => k.selected);

  const handleSubmit = (text: string) => {
    const trimmed = text.trim();
    if (
      !trimmed &&
      state.pendingImages.length === 0 &&
      state.pendingDocuments.length === 0
    ) {
      return;
    }
    // Clear immediately and hold empty until the host acknowledges, so mid-send
    // state patches / delayed setText echoes cannot resurrect the draft.
    composerStore.clearAfterSend();
    void ipcClient.invoke("composer.send", { text }).catch(() => {});
  };

  const handleDropFiles = (files: File[]) => {
    if (files.length === 0) return;
    void ipcClient.invokeWithFiles("composer.dropFiles", files).catch(() => {});
  };

  const openNativeMenu = (method: string, button: HTMLElement | null) => {
    if (!button) return;
    const rect = button.getBoundingClientRect();
    void ipcClient
      .invoke(method, { x: rect.left, y: rect.bottom + 4 })
      .catch(() => {});
  };

  const toggleRunOnMenu = (button: HTMLElement | null) => {
    setOpenMenu(null);
    openNativeMenu("composer.openRunOnMenu", button);
  };

  const toggleToolAccessMenu = (button: HTMLElement | null) => {
    setOpenMenu(null);
    openNativeMenu("composer.openToolAccessMenu", button);
  };

  const handleSendPointerDown = (e: React.PointerEvent<HTMLButtonElement>) => {
    if ((typeof e.button === "number" && e.button !== 0) || state.isReadingAttachments) return;
    sendPressActiveRef.current = true;
    speechTriggeredRef.current = false;
    if (pressTimerRef.current) clearTimeout(pressTimerRef.current);
    if (state.isSpeechAvailable) {
      pressTimerRef.current = setTimeout(() => {
        if (!sendPressActiveRef.current) return;
        speechTriggeredRef.current = true;
        void ipcClient.invoke("composer.speechStart").catch(() => {});
      }, LONG_PRESS_SPEECH_MS);
    }
  };

  const handleSendPointerUp = () => {
    if (pressTimerRef.current) {
      clearTimeout(pressTimerRef.current);
      pressTimerRef.current = null;
    }
    if (!sendPressActiveRef.current && !speechTriggeredRef.current) return;
    sendPressActiveRef.current = false;

    if (speechTriggeredRef.current || state.isSpeechListening) {
      speechTriggeredRef.current = false;
      void ipcClient.invoke("composer.speechStop").catch(() => {});
      return;
    }

    handleSubmit(state.composerText);
  };

  const handleSendPointerCancel = () => {
    if (pressTimerRef.current) {
      clearTimeout(pressTimerRef.current);
      pressTimerRef.current = null;
    }
    sendPressActiveRef.current = false;
    if (speechTriggeredRef.current || state.isSpeechListening) {
      speechTriggeredRef.current = false;
      void ipcClient.invoke("composer.speechStop").catch(() => {});
    }
  };

  const ringRadius = 6.5;
  const ringCircumference = 2 * Math.PI * ringRadius;
  const ringPercent = Math.max(0, Math.min(100, state.contextMeter.percent || 0));
  const ringDashOffset = ringCircumference * (1 - ringPercent / 100);

  const workspaceLabel =
    state.currentSessionTitle?.trim() ||
    state.runOnDisplayName?.trim() ||
    "Athlon";

  const plusMenu = (
    <>
      <button
        type="button"
        className="composer-tool-btn"
        title="Add attachment or knowledge"
        aria-label="Add attachment or knowledge"
        onClick={() => setOpenMenu((prev) => (prev === "plus" ? null : "plus"))}
      >
        <Plus size={15} />
      </button>
      {openMenu === "plus" ? (
        <div className="composer-popover composer-plus-popover">
          <button
            type="button"
            className="composer-menu-item"
            onClick={() => {
              setOpenMenu(null);
              void ipcClient.invoke("composer.selectAttachments").catch(() => {});
            }}
          >
            <ImagePlus size={14} />
            <span className="composer-menu-item-label">Add files or images</span>
          </button>
          {state.knowledgeCollections.length > 0 ? (
            <>
              <div className="composer-menu-divider" />
              <div className="composer-menu-section-title">Knowledge</div>
              {state.knowledgeCollections.map((mod) => (
                <button
                  key={mod.id}
                  type="button"
                  className={`composer-menu-item${mod.selected ? " is-selected" : ""}`}
                  onClick={() =>
                    void ipcClient
                      .invoke("composer.toggleKnowledge", { id: mod.id })
                      .catch(() => {})
                  }
                >
                  <BookOpen size={13} />
                  <span className="composer-menu-item-label">{mod.name}</span>
                  {mod.selected ? <Check size={13} /> : null}
                </button>
              ))}
            </>
          ) : null}
        </div>
      ) : null}
    </>
  );

  const moreMenu = (
    <>
      <button
        type="button"
        className={`composer-tool-btn${openMenu === "more" ? " is-active" : ""}`}
        title="More"
        aria-label="More"
        aria-haspopup="menu"
        aria-expanded={openMenu === "more"}
        onClick={() => setOpenMenu((prev) => (prev === "more" ? null : "more"))}
      >
        <MoreHorizontal size={15} />
      </button>
      {openMenu === "more" ? (
        <div className="composer-popover composer-more-popover" role="menu">
          <div className="composer-more-workspace">
            <Folder size={14} />
            <span>{workspaceLabel}</span>
          </div>
          <div className="composer-menu-divider" />
          <button
            type="button"
            className="composer-menu-item"
            role="menuitem"
            onClick={() => {
              setOpenMenu(null);
              void ipcClient
                .invoke("sidebar.navigate", { target: "Knowledge" })
                .catch(() => {});
            }}
          >
            <BookOpen size={14} />
            <span className="composer-menu-item-label">
              {sidebarLabels.knowledge || "Knowledge"}
            </span>
          </button>
          <button
            type="button"
            className="composer-menu-item"
            role="menuitem"
            onClick={() => {
              setOpenMenu(null);
              void ipcClient.invoke("sidebar.navigate", { target: "Teams" }).catch(() => {});
            }}
          >
            <Users size={14} />
            <span className="composer-menu-item-label">
              {sidebarLabels.agentTeams || "Agent Teams"}
            </span>
          </button>
          <div className="composer-menu-divider" />
          <button
            type="button"
            className="composer-menu-item"
            role="menuitem"
            onClick={() => {
              setOpenMenu(null);
              scheduledSendStore.openModal(state.composerText);
            }}
          >
            <Clock size={14} />
            <span className="composer-menu-item-label">Schedule a send…</span>
          </button>
        </div>
      ) : null}
    </>
  );

  const contextMeterControl = state.contextMeter.visible ? (
    <div className="composer-menu-anchor">
      <button
        type="button"
        className={`composer-meter-btn${
          state.contextMeter.isCritical
            ? " is-critical"
            : state.contextMeter.isWarning
            ? " is-warning"
            : ""
        }`}
        title={state.contextMeter.tooltip || state.contextMeter.label}
        onClick={() => setOpenMenu((prev) => (prev === "context" ? null : "context"))}
      >
        <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
          <circle
            cx="8"
            cy="8"
            r={ringRadius}
            fill="none"
            stroke="currentColor"
            strokeOpacity="0.22"
            strokeWidth="2"
          />
          <circle
            cx="8"
            cy="8"
            r={ringRadius}
            fill="none"
            stroke="currentColor"
            strokeWidth="2"
            strokeDasharray={ringCircumference}
            strokeDashoffset={ringDashOffset}
            transform="rotate(-90 8 8)"
          />
        </svg>
      </button>
      {openMenu === "context" ? (
        <div className="composer-popover composer-context-popover">
          <div className="composer-context-header">
            <div className="composer-context-title">
              {state.contextMeter.title || "Context usage"}
            </div>
            <button
              type="button"
              className="composer-context-close"
              aria-label="Close"
              onClick={() => setOpenMenu(null)}
            >
              <X size={14} />
            </button>
          </div>
          <div className="composer-context-stats">
            <span className="composer-context-percent">{state.contextMeter.label}</span>
            {state.contextMeter.tooltip ? (
              <span className="composer-context-sub">{state.contextMeter.tooltip}</span>
            ) : null}
          </div>
          {(state.contextMeter.categories?.length ?? 0) > 0 ? (
            <>
              <div className="composer-context-bar">
                {state.contextMeter.categories!.map((cat) => (
                  <span
                    key={cat.id}
                    className="composer-context-bar-seg"
                    style={{
                      flexGrow: cat.share,
                      background: cat.color,
                    }}
                    title={`${cat.label}: ${cat.tokensLabel}`}
                  />
                ))}
              </div>
              <div className="composer-context-cats">
                {state.contextMeter.categories!.map((cat) => (
                  <div key={cat.id} className="composer-context-cat">
                    <span
                      className="composer-context-swatch"
                      style={{ background: cat.color }}
                    />
                    <span className="composer-context-cat-label">{cat.label}</span>
                    <span className="composer-context-cat-tokens">{cat.tokensLabel}</span>
                  </div>
                ))}
              </div>
            </>
          ) : null}
          {state.contextMeter.breakdownNote ? (
            <div className="composer-context-note">{state.contextMeter.breakdownNote}</div>
          ) : null}
          {state.contextMeter.isCompacting ? (
            <div className="composer-context-note">
              {state.contextMeter.compactingLabel || "Compacting…"}
            </div>
          ) : null}
          <div className="composer-context-actions">
            {state.contextMeter.canCompact ? (
              <button
                type="button"
                className={`composer-pill-btn${
                  state.contextMeter.isCritical ? " primary danger" : ""
                }`}
                onClick={() => {
                  setOpenMenu(null);
                  void ipcClient.invoke("composer.compactContext").catch(() => {});
                }}
              >
                {state.contextMeter.compactLabel || "Compact"}
              </button>
            ) : null}
            {state.contextMeter.canClear ? (
              <button
                type="button"
                className="composer-pill-btn"
                onClick={() => {
                  setOpenMenu(null);
                  // Confirm dialog is host-modal; allow time for the user to answer.
                  void ipcClient.invoke("composer.clearContext", undefined, 120_000).catch(() => {});
                }}
              >
                {state.contextMeter.clearLabel || "Clear"}
              </button>
            ) : null}
          </div>
        </div>
      ) : null}
    </div>
  ) : null;

  const currentReasoning =
    REASONING_OPTIONS.find((item) => item.id === state.reasoningEffort) ?? REASONING_OPTIONS[2];
  const reasoningIndex = reasoningEffortIndex(state.reasoningEffort);
  const reasoningPct = (reasoningIndex / (REASONING_OPTIONS.length - 1)) * 100;

  const applyReasoningFromClientY = (clientY: number) => {
    const track = reasoningTrackRef.current;
    if (!track) return;
    const rect = track.getBoundingClientRect();
    const t = 1 - (clientY - rect.top) / Math.max(rect.height, 1);
    const nextIndex = Math.max(
      0,
      Math.min(REASONING_OPTIONS.length - 1, Math.round(t * (REASONING_OPTIONS.length - 1)))
    );
    const next = REASONING_OPTIONS[nextIndex];
    if (next && next.id !== state.reasoningEffort) {
      setReasoningEffort(next.id);
    }
  };

  const reasoningControl = (
    <div className="composer-menu-anchor" ref={reasoningMenuRef}>
      <button
        type="button"
        className={`composer-selector-btn composer-reasoning-btn${
          state.reasoningEffort !== "off" ? " is-active" : ""
        }`}
        title={`Reasoning: ${currentReasoning.label}`}
        aria-label={`Reasoning: ${currentReasoning.label}`}
        aria-expanded={openMenu === "reasoning"}
        onClick={() => setOpenMenu((prev) => (prev === "reasoning" ? null : "reasoning"))}
      >
        <Lightbulb size={13} />
        <span className="composer-selector-label">{currentReasoning.label}</span>
        <ChevronDown size={12} />
      </button>
      {openMenu === "reasoning" ? (
        <div
          className="composer-popover composer-reasoning-popover"
          role="dialog"
          aria-label="Reasoning"
        >
          <div className="composer-reasoning-header">
            <div className="composer-reasoning-title">Reasoning</div>
            <div className="composer-reasoning-subtitle">{currentReasoning.description}</div>
          </div>
          <div className="composer-reasoning-slider">
            <div
              ref={reasoningTrackRef}
              className="composer-reasoning-track-wrap"
              role="slider"
              tabIndex={0}
              aria-orientation="vertical"
              aria-valuemin={0}
              aria-valuemax={REASONING_OPTIONS.length - 1}
              aria-valuenow={reasoningIndex}
              aria-valuetext={currentReasoning.label}
              aria-label="Reasoning effort"
              onPointerDown={(e) => {
                reasoningDragRef.current = true;
                e.currentTarget.setPointerCapture(e.pointerId);
                applyReasoningFromClientY(e.clientY);
              }}
              onPointerMove={(e) => {
                if (!reasoningDragRef.current) return;
                applyReasoningFromClientY(e.clientY);
              }}
              onPointerUp={(e) => {
                reasoningDragRef.current = false;
                applyReasoningFromClientY(e.clientY);
                try {
                  e.currentTarget.releasePointerCapture(e.pointerId);
                } catch {
                  /* already released */
                }
              }}
              onPointerCancel={() => {
                reasoningDragRef.current = false;
              }}
              onKeyDown={(e) => {
                let nextIndex = reasoningIndex;
                if (e.key === "ArrowUp" || e.key === "PageUp") nextIndex += 1;
                else if (e.key === "ArrowDown" || e.key === "PageDown") nextIndex -= 1;
                else if (e.key === "Home") nextIndex = 0;
                else if (e.key === "End") nextIndex = REASONING_OPTIONS.length - 1;
                else return;
                e.preventDefault();
                const next = REASONING_OPTIONS[
                  Math.max(0, Math.min(REASONING_OPTIONS.length - 1, nextIndex))
                ];
                if (next) setReasoningEffort(next.id);
              }}
            >
              <div className="composer-reasoning-track">
                <div
                  className="composer-reasoning-fill"
                  style={{ height: `${reasoningPct}%` }}
                />
                <div
                  className="composer-reasoning-thumb"
                  style={{ top: `${100 - reasoningPct}%` }}
                />
              </div>
              <div className="composer-reasoning-ticks" aria-hidden="true">
                {REASONING_OPTIONS.map((option) => (
                  <span key={option.id} />
                ))}
              </div>
            </div>
            <div className="composer-reasoning-levels">
              {REASONING_SLIDER_LEVELS.map((option) => {
                const selected = state.reasoningEffort === option.id;
                return (
                  <button
                    key={option.id}
                    type="button"
                    className={`composer-reasoning-level${selected ? " is-active" : ""}`}
                    aria-pressed={selected}
                    onClick={() => setReasoningEffort(option.id)}
                  >
                    <span className="composer-reasoning-label">{option.label}</span>
                    <span className="composer-reasoning-desc">{option.description}</span>
                  </button>
                );
              })}
            </div>
          </div>
        </div>
      ) : null}
    </div>
  );

  const modeControl = (
    <div className="composer-menu-anchor">
      <button
        type="button"
        className="composer-mode-btn"
        title={state.modeTooltip || state.selectedMode}
        onClick={() => setOpenMenu((prev) => (prev === "mode" ? null : "mode"))}
      >
        <span>{state.selectedMode}</span>
        <ChevronDown size={12} />
      </button>
      {openMenu === "mode" ? (
        <div className="composer-popover composer-mode-popover">
          {MODES.map((mode) => (
            <button
              key={mode}
              type="button"
              className={`composer-menu-item${
                state.selectedMode === mode ? " is-selected" : ""
              }`}
              onClick={() => {
                setOpenMenu(null);
                void ipcClient.invoke("composer.selectMode", { mode }).catch(() => {});
              }}
            >
              <span className="composer-menu-item-label">{mode}</span>
              {state.selectedMode === mode ? <Check size={13} /> : null}
            </button>
          ))}
          {state.selectedMode === "Teams" && state.availableTeams.length > 0 ? (
            <>
              <div className="composer-menu-divider" />
              <div className="composer-menu-section-title">Teams</div>
              {state.availableTeams.map((team) => (
                <button
                  key={team.id}
                  type="button"
                  className={`composer-menu-item${
                    state.selectedTeamId === team.id ? " is-selected" : ""
                  }`}
                  onClick={() => {
                    setOpenMenu(null);
                    void ipcClient
                      .invoke("composer.selectTeam", { teamId: team.id })
                      .catch(() => {});
                  }}
                >
                  <span className="composer-menu-item-label">{team.name}</span>
                  {state.selectedTeamId === team.id ? <Check size={13} /> : null}
                </button>
              ))}
            </>
          ) : null}
        </div>
      ) : null}
    </div>
  );

  const sendControls = (
    <>
      {state.isStopVisible ? (
        <button
          type="button"
          className="composer-circle-btn is-stop"
          title="Stop"
          aria-label="Stop"
          onClick={() => void ipcClient.invoke("composer.stop").catch(() => {})}
        >
          <Square size={11} fill="currentColor" />
        </button>
      ) : null}

      {!state.isCompacting ? (
        <button
          type="button"
          className={`composer-circle-btn is-send${
            state.isSpeechListening ? " is-listening" : ""
          }${state.isReadingAttachments ? " is-disabled" : ""}`}
          title={state.sendButtonTooltip || "Send"}
          aria-label={state.isSpeechListening ? "Stop voice input" : "Send"}
          disabled={state.isReadingAttachments}
          onPointerDown={handleSendPointerDown}
          onPointerUp={handleSendPointerUp}
          onPointerCancel={handleSendPointerCancel}
          onPointerLeave={() => {
            if (sendPressActiveRef.current && !speechTriggeredRef.current) {
              handleSendPointerCancel();
            }
          }}
        >
          {state.isSpeechListening ? <Mic size={14} /> : <ArrowUp size={15} />}
        </button>
      ) : null}
    </>
  );

  return (
    <div
      ref={dockRef}
      className={`composer-dock${isEmpty ? " is-empty" : " is-docked"}${
        state.isWorkspaceMaximized ? " is-hidden" : ""
      }`}
    >
      <div className={`composer-column${isEmpty ? " is-empty" : ""}`}>
        {isEmpty ? (
          <div className="composer-empty-hero">
            {state.welcomeTitle ? (
              <h1 className="composer-welcome-title">{state.welcomeTitle}</h1>
            ) : null}
            {state.welcomeDescription ? (
              <p className="composer-welcome-desc">{state.welcomeDescription}</p>
            ) : null}
          </div>
        ) : null}

        {state.isStatusVisible && state.statusText ? (
          <div className="composer-status-line">{state.statusText}</div>
        ) : null}

        <DebugActionBar state={state.debugBar} />
        <PlanActionBar state={state.planBar} />
        <QuestionBar state={state.questionBar} />
        <TaskPanelBar tasks={state.tasks} visible={state.showTaskPanel} />
        <QueuedTurnsBar turns={state.queuedTurns} />
        <ScheduledSendBanner />

        <div
          className={`composer-card${isDragOver ? " is-drag-over" : ""}${
            isEmpty ? " is-empty-card" : ""
          }${state.isBusy || state.isStopVisible ? " is-generating" : ""}`}
          onDragOver={(e) => {
            if (e.dataTransfer?.types?.includes("Files")) {
              e.preventDefault();
              setIsDragOver(true);
            }
          }}
          onDragLeave={() => setIsDragOver(false)}
          onDrop={(e) => {
            setIsDragOver(false);
            const files = e.dataTransfer?.files;
            if (files && files.length > 0) {
              e.preventDefault();
              handleDropFiles(Array.from(files));
            }
          }}
        >
          {state.pendingImages.length > 0 || state.pendingDocuments.length > 0 ? (
            <div className="composer-chips-row">
              {state.pendingImages.map((img, idx) => (
                <div key={`${img.id}-${idx}`} className="composer-image-chip">
                  {img.dataUrl ? (
                    <img src={img.dataUrl} alt={img.fileName} className="composer-image-thumb" />
                  ) : null}
                  <span className="composer-chip-name">{img.fileName}</span>
                  <button
                    type="button"
                    className="composer-chip-remove"
                    aria-label={`Remove ${img.fileName}`}
                    onClick={() =>
                      void ipcClient
                        .invoke("composer.removeImage", {
                          index: img.index ?? idx,
                          fileName: img.fileName,
                        })
                        .catch(() => {})
                    }
                  >
                    <X size={12} />
                  </button>
                </div>
              ))}
              {state.pendingDocuments.map((doc) => (
                <div key={doc.filePath} className="composer-file-chip" title={doc.filePath}>
                  <FileText size={13} />
                  <span className="composer-chip-name">{doc.fileName}</span>
                  <button
                    type="button"
                    className="composer-chip-remove"
                    aria-label={`Remove ${doc.fileName}`}
                    onClick={() =>
                      void ipcClient
                        .invoke("composer.removeDocument", { filePath: doc.filePath })
                        .catch(() => {})
                    }
                  >
                    <X size={12} />
                  </button>
                </div>
              ))}
            </div>
          ) : null}

          <div className="composer-input-slot">
            <ComposerEditor
              value={state.composerText}
              valueVersion={state.composerTextVersion}
              placeholder={state.placeholder || "Ask anything — @ for files, / for commands"}
              isEmptyLayout={isEmpty}
              onChange={(text) => composerStore.setLocalText(text)}
              onSubmit={handleSubmit}
              onFilesDrop={handleDropFiles}
            />
          </div>

          <div className="composer-footer">
            <div className="composer-footer-left">
              <div className="composer-menu-anchor">{plusMenu}</div>
              <div className="composer-menu-anchor">{moreMenu}</div>

              {state.runOnDisplayName ? (
                <button
                  type="button"
                  className="composer-selector-btn"
                  onClick={(e) => toggleRunOnMenu(e.currentTarget)}
                >
                  <span className="composer-selector-label">{state.runOnDisplayName}</span>
                  <ChevronDown size={12} />
                </button>
              ) : null}

              {state.toolAccessDisplayName ? (
                <button
                  type="button"
                  className="composer-selector-btn"
                  onClick={(e) => toggleToolAccessMenu(e.currentTarget)}
                >
                  <span className="composer-selector-label">{state.toolAccessDisplayName}</span>
                  <ChevronDown size={12} />
                </button>
              ) : null}

              {modeControl}
              {contextMeterControl}
            </div>

            <div className="composer-footer-right">
              {reasoningControl}
              {sendControls}
            </div>
          </div>

          {selectedKnowledge.length > 0 ? (
            <div className="composer-knowledge-row">
              {selectedKnowledge.map((mod) => (
                <div key={mod.id} className="composer-knowledge-chip">
                  <BookOpen size={12} />
                  <span>{mod.name}</span>
                  <button
                    type="button"
                    className="composer-chip-remove"
                    aria-label={`Remove ${mod.name}`}
                    onClick={() =>
                      void ipcClient
                        .invoke("composer.toggleKnowledge", { id: mod.id })
                        .catch(() => {})
                    }
                  >
                    <X size={11} />
                  </button>
                </div>
              ))}
            </div>
          ) : null}
        </div>
      </div>
      <ScheduleSendModal />
    </div>
  );
}
