import { useEffect, useRef, useState } from "react";
import {
  ArrowUp,
  BookOpen,
  Check,
  ChevronDown,
  FileText,
  ImagePlus,
  Mic,
  Plus,
  Square,
  X,
} from "lucide-react";
import {
  type ComposerMenuOption,
  type ComposerStateSnapshot,
  composerStore,
} from "../../state/composerStore";
import { ipcClient } from "../../protocol/ipc";
import { ComposerEditor } from "./ComposerEditor";
import {
  DebugActionBar,
  PlanActionBar,
  QuestionBar,
  QueuedTurnsBar,
  TaskPanelBar,
} from "./ComposerActionBars";

const LONG_PRESS_SPEECH_MS = 400;
const MODES = ["Agent", "Plan", "Debug", "Teams", "Ask"] as const;

interface MenuResponse {
  items: (ComposerMenuOption & { index?: number })[];
}

export function ComposerDock({ state }: { state: ComposerStateSnapshot }) {
  const [openMenu, setOpenMenu] = useState<
    null | "plus" | "mode" | "runOn" | "toolAccess" | "context"
  >(null);
  const [runOnItems, setRunOnItems] = useState<(ComposerMenuOption & { index?: number })[]>([]);
  const [toolAccessItems, setToolAccessItems] = useState<
    (ComposerMenuOption & { index?: number })[]
  >([]);
  const [isDragOver, setIsDragOver] = useState(false);

  const dockRef = useRef<HTMLDivElement>(null);
  const pressTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const speechTriggeredRef = useRef(false);
  const sendPressActiveRef = useRef(false);

  useEffect(() => {
    if (!openMenu) return;
    const onDocClick = (e: MouseEvent) => {
      if (dockRef.current && !dockRef.current.contains(e.target as Node)) {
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

  const isEmpty = !state.hasChatMessages;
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
    void ipcClient.invoke("composer.send", { text }).catch(() => {});
  };

  const handleDropFiles = (files: File[]) => {
    if (files.length === 0) return;
    void ipcClient.invokeWithFiles("composer.dropFiles", files).catch(() => {});
  };

  const toggleRunOnMenu = async () => {
    if (openMenu === "runOn") {
      setOpenMenu(null);
      return;
    }
    try {
      const res = await ipcClient.invoke<MenuResponse>("composer.getRunOnMenu");
      setRunOnItems(res?.items || []);
      setOpenMenu("runOn");
    } catch {
      setOpenMenu(null);
    }
  };

  const toggleToolAccessMenu = async () => {
    if (openMenu === "toolAccess") {
      setOpenMenu(null);
      return;
    }
    try {
      const res = await ipcClient.invoke<MenuResponse>("composer.getToolAccessMenu");
      setToolAccessItems(res?.items || []);
      setOpenMenu("toolAccess");
    } catch {
      setOpenMenu(null);
    }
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

        <div className="composer-selectors-row">
          {state.runOnDisplayName ? (
            <div className="composer-menu-anchor">
              <button
                type="button"
                className="composer-selector-btn"
                onClick={() => void toggleRunOnMenu()}
              >
                <span className="composer-selector-label">{state.runOnDisplayName}</span>
                <ChevronDown size={12} />
              </button>
              {openMenu === "runOn" ? (
                <div className="composer-popover composer-menu-popover">
                  {runOnItems.map((item) =>
                    item.isDivider ? (
                      <div key={item.id} className="composer-menu-divider" />
                    ) : (
                      <button
                        key={item.id}
                        type="button"
                        disabled={item.disabled}
                        className={`composer-menu-item${item.selected ? " is-selected" : ""}`}
                        onClick={() => {
                          setOpenMenu(null);
                          void ipcClient
                            .invoke("composer.invokeRunOnItem", { index: item.index ?? -1 })
                            .catch(() => {});
                        }}
                      >
                        <span className="composer-menu-item-label">{item.label}</span>
                        {item.selected ? <Check size={13} /> : null}
                      </button>
                    )
                  )}
                </div>
              ) : null}
            </div>
          ) : null}

          {state.toolAccessDisplayName ? (
            <div className="composer-menu-anchor">
              <button
                type="button"
                className="composer-selector-btn"
                onClick={() => void toggleToolAccessMenu()}
              >
                <span className="composer-selector-label">{state.toolAccessDisplayName}</span>
                <ChevronDown size={12} />
              </button>
              {openMenu === "toolAccess" ? (
                <div className="composer-popover composer-menu-popover">
                  {toolAccessItems.map((item) =>
                    item.isDivider ? (
                      <div key={item.id} className="composer-menu-divider" />
                    ) : (
                      <button
                        key={item.id}
                        type="button"
                        disabled={item.disabled}
                        className={`composer-menu-item${item.selected ? " is-selected" : ""}`}
                        onClick={() => {
                          setOpenMenu(null);
                          void ipcClient
                            .invoke("composer.invokeToolAccessItem", { index: item.index ?? -1 })
                            .catch(() => {});
                        }}
                      >
                        <span className="composer-menu-item-label">{item.label}</span>
                        {item.selected ? <Check size={13} /> : null}
                      </button>
                    )
                  )}
                </div>
              ) : null}
            </div>
          ) : null}
        </div>

        <DebugActionBar state={state.debugBar} />
        <PlanActionBar state={state.planBar} />
        <QuestionBar state={state.questionBar} />
        <TaskPanelBar tasks={state.tasks} visible={state.showTaskPanel} />
        <QueuedTurnsBar turns={state.queuedTurns} />

        <div
          className={`composer-card${isDragOver ? " is-drag-over" : ""}${
            isEmpty ? " is-empty-card" : ""
          }`}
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

          <div className={`composer-body${isEmpty ? " is-empty-body" : ""}`}>
            <div className="composer-plus-slot composer-menu-anchor">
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
            </div>

            <div className="composer-input-slot">
              <ComposerEditor
                value={state.composerText}
                valueVersion={state.composerTextVersion}
                placeholder={state.placeholder || "Message..."}
                isEmptyLayout={isEmpty}
                onChange={(text) => composerStore.setLocalText(text)}
                onSubmit={handleSubmit}
                onFilesDrop={handleDropFiles}
              />
            </div>

            <div className="composer-actions-slot">
              {state.contextMeter.visible ? (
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
                      <div className="composer-context-title">{state.contextMeter.label}</div>
                      {state.contextMeter.tooltip ? (
                        <div className="composer-context-sub">{state.contextMeter.tooltip}</div>
                      ) : null}
                      <div className="composer-context-actions">
                        {state.contextMeter.canCompact ? (
                          <button
                            type="button"
                            className="composer-pill-btn primary"
                            onClick={() => {
                              setOpenMenu(null);
                              void ipcClient.invoke("composer.compactContext").catch(() => {});
                            }}
                          >
                            Compact
                          </button>
                        ) : null}
                        <button
                          type="button"
                          className="composer-pill-btn"
                          onClick={() => {
                            setOpenMenu(null);
                            void ipcClient.invoke("composer.clearContext").catch(() => {});
                          }}
                        >
                          Clear
                        </button>
                      </div>
                    </div>
                  ) : null}
                </div>
              ) : null}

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
    </div>
  );
}
