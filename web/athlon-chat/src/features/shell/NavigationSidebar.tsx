import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import {
  ArrowUpCircle,
  Camera,
  Check,
  ChevronDown,
  ChevronRight,
  Edit3,
  ExternalLink,
  Cloud,
  Folder,
  FolderOpen,
  LayoutGrid,
  MoreHorizontal,
  PanelLeft,
  Pencil,
  Pin,
  Plus,
  Search,
  Send,
  Settings,
  Square,
  Trash2,
  Users,
  Video,
  X,
} from "lucide-react";
import { openCaptureWindow } from "../capture/CaptureWindowModal";
import { openRecordWindow } from "../record/RecordWindowEngine";
import { ActivitySparkIcon } from "../timeline/icons/ActivitySparkIcon";
import { sidebarStore, type SidebarStateSnapshot } from "./sidebarStore";
import { filterSidebarGroups } from "./sidebarSessionFilter";
import { ipcClient } from "../../protocol/ipc";

export function NavigationSidebar() {
  const state = useSyncExternalStore(
    sidebarStore.subscribe,
    sidebarStore.getSnapshot,
    sidebarStore.getSnapshot
  );
  const [editingQueueId, setEditingQueueId] = useState<string | null>(null);
  const [queueDraft, setQueueDraft] = useState("");
  const [editingSessionId, setEditingSessionId] = useState<string | null>(null);
  const [sessionDraft, setSessionDraft] = useState("");
  const [moreOpen, setMoreOpen] = useState(false);
  const [sessionQuery, setSessionQuery] = useState("");
  const moreWrapRef = useRef<HTMLDivElement>(null);
  const visibleGroups = filterSidebarGroups(state.groups, sessionQuery);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<SidebarStateSnapshot>>("sidebar.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          sidebarStore.applyPatch(1, snap);
        }
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (!moreOpen) return;

    const onPointerDown = (event: PointerEvent) => {
      if (!moreWrapRef.current?.contains(event.target as Node)) {
        setMoreOpen(false);
      }
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setMoreOpen(false);
      }
    };

    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [moreOpen]);

  const call = (method: string, params?: Record<string, unknown>) => {
    void ipcClient.invoke(method, params).catch(() => {});
  };

  const beginSessionRename = (sessionId: string, title: string) => {
    setEditingSessionId(sessionId);
    setSessionDraft(title);
  };

  const commitSessionRename = (sessionId: string, draft: string) => {
    setEditingSessionId(null);
    setSessionDraft("");
    const title = draft.trim();
    // Blank or unchanged drafts are a no-op: the host would reject an empty title anyway.
    if (title.length === 0) return;
    call("sidebar.renameSession", { sessionId, title });
  };

  const navigateAndClose = (target: string) => {
    setMoreOpen(false);
    call("sidebar.navigate", { target });
  };

  const openAthlonWeb = () => {
    setMoreOpen(false);
    call("sidebar.openAthlonWeb");
  };

  const openChatRoom = () => {
    setMoreOpen(false);
    call("sidebar.openChatRoom");
  };

  const openCapture = () => {
    setMoreOpen(false);
    void openCaptureWindow();
  };

  const openRecord = () => {
    setMoreOpen(false);
    openRecordWindow();
  };

  return (
    <aside className="nav-sidebar">
      <div className="nav-sidebar-top">
        <button
          type="button"
          className="nav-icon-btn"
          title={state.navigationSidebarToggleTooltip || "Toggle sidebar"}
          aria-label={state.navigationSidebarToggleTooltip || "Toggle sidebar"}
          onClick={() => call("shell.toggleNavigationSidebar")}
        >
          <PanelLeft size={16} />
        </button>

        <button
          type="button"
          className="nav-primary-btn"
          title={state.labels.newSessionTooltip}
          onClick={() => call("sidebar.newSession")}
        >
          <Send size={14} />
          <span>{state.labels.newAgent}</span>
        </button>

        <button
          type="button"
          className="nav-primary-btn"
          title={state.labels.skillHub}
          onClick={() => call("sidebar.navigate", { target: "SkillHub" })}
        >
          <LayoutGrid size={14} />
          <span>{state.labels.skillHub}</span>
        </button>
        <label className="nav-session-search-wrap">
          <Search size={13} />
          <input
            className="nav-session-search"
            value={sessionQuery}
            placeholder="Search conversations"
            aria-label="Search conversations"
            onChange={(e) => setSessionQuery(e.target.value)}
          />
        </label>
      </div>

      <div className="nav-sidebar-scroll">
        {!state.hasAgentRecords || state.groups.length === 0 ? (
          <div className="nav-empty-text">{state.labels.noAgentRecords}</div>
        ) : (
          <div className="nav-groups">
            {visibleGroups.map((group) => (
              <div key={group.key} className="nav-group">
                <div className="nav-group-header">
                  <button
                    type="button"
                    className="nav-group-toggle"
                    title={
                      group.isRemote
                        ? `Cloud · ${group.workspacePath || group.title}`
                        : group.workspacePath || group.title
                    }
                    onClick={() => call("sidebar.toggleGroup", { groupKey: group.key })}
                  >
                    {group.isExpanded ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
                    {group.isRemote ? (
                      <Cloud
                        size={14}
                        className="nav-group-kind-icon is-remote"
                        aria-label="Cloud workspace"
                      />
                    ) : group.isExpanded ? (
                      <FolderOpen
                        size={14}
                        className="nav-group-kind-icon is-local"
                        aria-label="Local workspace"
                      />
                    ) : (
                      <Folder
                        size={14}
                        className="nav-group-kind-icon is-local"
                        aria-label="Local workspace"
                      />
                    )}
                    <span className="nav-group-title">{group.title}</span>
                    {group.hasRunningSessions ? (
                      <ActivitySparkIcon className="nav-running-spark" title="Running" />
                    ) : null}
                  </button>
                  {group.hasWorkspace ? (
                    <button
                      type="button"
                      className="nav-group-action"
                      title={state.labels.newSessionTooltip}
                      aria-label={`New session in ${group.title}`}
                      onClick={() =>
                        call("sidebar.newSessionInWorkspace", { groupKey: group.key })
                      }
                    >
                      <Plus size={13} />
                    </button>
                  ) : null}
                </div>

                {group.isExpanded ? (
                  <div className="nav-group-items">
                    {group.items.map((item) => (
                      <div
                        key={item.id}
                        className={`nav-session-row${item.isActive ? " is-active" : ""}${
                          item.isRunning ? " is-running" : ""
                        }${item.isPinned ? " is-pinned" : ""}`}
                      >
                        {editingSessionId === item.id ? (
                          <input
                            type="text"
                            className="nav-session-rename"
                            autoFocus
                            value={sessionDraft}
                            aria-label={`Rename ${item.title}`}
                            onChange={(e) => setSessionDraft(e.target.value)}
                            onBlur={() => {
                              commitSessionRename(item.id, sessionDraft);
                            }}
                            onKeyDown={(e) => {
                              if (e.key === "Enter" && !e.nativeEvent.isComposing) {
                                e.preventDefault();
                                commitSessionRename(item.id, sessionDraft);
                              } else if (e.key === "Escape") {
                                e.preventDefault();
                                setEditingSessionId(null);
                                setSessionDraft("");
                              }
                            }}
                          />
                        ) : (
                          <button
                            type="button"
                            className="nav-session-main"
                            title={item.statusText || item.title}
                            onClick={() => call("sidebar.loadSession", { sessionId: item.id })}
                            onDoubleClick={() => beginSessionRename(item.id, item.title)}
                          >
                            {item.isRunning ? (
                              <ActivitySparkIcon className="nav-running-spark" title="Running" />
                            ) : null}
                            <span className="nav-session-title">{item.title}</span>
                          </button>
                        )}
                        {item.metaText && editingSessionId !== item.id ? (
                          <span className="nav-session-time" aria-hidden={item.isRunning}>
                            {item.metaText}
                          </span>
                        ) : null}
                        <div className="nav-session-actions">
                          <button
                            type="button"
                            className="nav-session-pin"
                            title={item.isPinned ? "Unpin" : "Pin"}
                            aria-label={`${item.isPinned ? "Unpin" : "Pin"} ${item.title}`}
                            onClick={() => call("sidebar.togglePin", { sessionId: item.id })}
                          >
                            <Pin size={11} />
                          </button>
                          {item.isRunning ? (
                            <button
                              type="button"
                              className="nav-session-stop"
                              title="Stop"
                              aria-label={`Stop ${item.title}`}
                              onClick={() => call("sidebar.stopSession", { sessionId: item.id })}
                            >
                              <Square size={10} fill="currentColor" />
                            </button>
                          ) : null}
                          <button
                            type="button"
                            className="nav-session-rename-btn"
                            title="Rename"
                            aria-label={`Rename ${item.title}`}
                            onClick={() => beginSessionRename(item.id, item.title)}
                          >
                            <Pencil size={11} />
                          </button>
                          <button
                            type="button"
                            className="nav-session-delete"
                            title="Delete"
                            aria-label={`Delete ${item.title}`}
                            onClick={() => call("sidebar.deleteSession", { sessionId: item.id })}
                          >
                            <X size={11} strokeWidth={2.4} />
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                ) : null}
              </div>
            ))}
          </div>
        )}
      </div>

      {state.queuedTurns.length > 0 ? (
        <div className="nav-section-card">
          <div className="nav-section-header">Queued ({state.queuedTurns.length})</div>
          {state.queuedTurns.map((q) => {
            const isEditing = editingQueueId === q.queueId;
            return (
              <div key={q.queueId} className="nav-queue-row">
                {isEditing ? (
                  <>
                    <input
                      type="text"
                      className="nav-queue-input"
                      value={queueDraft}
                      onChange={(e) => setQueueDraft(e.target.value)}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" && !e.nativeEvent.isComposing) {
                          e.preventDefault();
                          call("composer.queueSave", { queueId: q.queueId, text: queueDraft });
                          setEditingQueueId(null);
                        } else if (e.key === "Escape") {
                          setEditingQueueId(null);
                        }
                      }}
                    />
                    <button
                      type="button"
                      className="nav-mini-btn"
                      onClick={() => {
                        call("composer.queueSave", { queueId: q.queueId, text: queueDraft });
                        setEditingQueueId(null);
                      }}
                    >
                      <Check size={12} />
                    </button>
                    <button
                      type="button"
                      className="nav-mini-btn"
                      onClick={() => setEditingQueueId(null)}
                    >
                      <X size={12} />
                    </button>
                  </>
                ) : (
                  <>
                    <span className="nav-queue-text">
                      {q.previewText || q.text || `[${q.imageCount} image(s)]`}
                    </span>
                    <button
                      type="button"
                      className="nav-mini-btn"
                      onClick={() => {
                        setEditingQueueId(q.queueId);
                        setQueueDraft(q.text);
                      }}
                    >
                      <Edit3 size={12} />
                    </button>
                    <button
                      type="button"
                      className="nav-mini-btn"
                      onClick={() => call("composer.queueRemove", { queueId: q.queueId })}
                    >
                      <Trash2 size={12} />
                    </button>
                  </>
                )}
              </div>
            );
          })}
        </div>
      ) : null}

      <div className="nav-account-bar">
        <div className="nav-more-wrap" ref={moreWrapRef}>
          <button
            type="button"
            className={`nav-more-trigger${moreOpen ? " is-open" : ""}`}
            title={state.labels.more}
            aria-label={state.labels.more}
            aria-haspopup="menu"
            aria-expanded={moreOpen}
            onClick={() => setMoreOpen((open) => !open)}
          >
            <MoreHorizontal size={16} />
          </button>

          {moreOpen ? (
            <div className="nav-more-menu" role="menu">
              <button
                type="button"
                className="nav-more-item"
                role="menuitem"
                onClick={openCapture}
              >
                <Camera size={15} />
                <span>Capture Window</span>
              </button>
              <button
                type="button"
                className="nav-more-item"
                role="menuitem"
                onClick={openRecord}
              >
                <Video size={15} />
                <span>Record Window</span>
              </button>
              <button
                type="button"
                className="nav-more-item"
                role="menuitem"
                onClick={openChatRoom}
              >
                <Users size={15} />
                <span>{state.labels.teams}</span>
              </button>
              <button
                type="button"
                className="nav-more-item"
                role="menuitem"
                onClick={openAthlonWeb}
              >
                <ExternalLink size={15} />
                <span>{state.labels.athlonWeb}</span>
              </button>
              <div className="nav-more-separator" role="separator" />
              <button
                type="button"
                className="nav-more-item"
                role="menuitem"
                onClick={() => navigateAndClose("Settings")}
              >
                <Settings size={15} />
                <span>{state.labels.settings || state.labels.settingsTooltip}</span>
              </button>
            </div>
          ) : null}
        </div>

        <button
          type="button"
          className="nav-account-identity"
          disabled={!state.account.isSsoUserVisible}
          title={state.account.isSsoUserVisible ? state.labels.logoutTooltip : undefined}
          onClick={() => call("sidebar.ssoLogout")}
        >
          <span className="nav-avatar">{state.account.avatarInitial || "A"}</span>
          <span className="nav-account-text">
            <span className="nav-account-title">{state.account.title}</span>
            {state.account.subtitle ? (
              <span className="nav-account-sub">{state.account.subtitle}</span>
            ) : null}
          </span>
        </button>

        {state.update?.visible ? (
          <button
            type="button"
            className={`nav-update-pill${state.update.isInstalling ? " is-installing" : ""}`}
            title={state.update.tooltip || state.update.label}
            disabled={state.update.isInstalling}
            onClick={() => call("sidebar.openUpdateDialog")}
          >
            <ArrowUpCircle size={13} />
            <span>
              {state.update.isInstalling
                ? state.update.installingLabel || "Updating…"
                : state.update.label || "Update"}
            </span>
          </button>
        ) : null}
      </div>
    </aside>
  );
}
