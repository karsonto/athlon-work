import { useEffect, useState, useSyncExternalStore } from "react";
import {
  BookOpen,
  CalendarClock,
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Circle,
  Edit3,
  Folder,
  FolderOpen,
  LayoutGrid,
  Loader2,
  PanelLeft,
  Plus,
  Send,
  Settings,
  Square,
  Trash2,
  Users,
  X,
} from "lucide-react";
import { sidebarStore, type SidebarStateSnapshot } from "../../state/sidebarStore";
import { ipcClient } from "../../protocol/ipc";

export function NavigationSidebar() {
  const state = useSyncExternalStore(
    sidebarStore.subscribe,
    sidebarStore.getSnapshot,
    sidebarStore.getSnapshot
  );
  const [editingQueueId, setEditingQueueId] = useState<string | null>(null);
  const [queueDraft, setQueueDraft] = useState("");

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

  const call = (method: string, params?: Record<string, unknown>) => {
    void ipcClient.invoke(method, params).catch(() => {});
  };

  return (
    <aside className="nav-sidebar">
      <div className="nav-sidebar-top">
        <button
          type="button"
          className="nav-icon-btn"
          title={state.navigationSidebarToggleTooltip || "Toggle sidebar"}
          aria-label={state.navigationSidebarToggleTooltip || "Toggle sidebar"}
          onClick={() => call("sidebar.toggleSidebar")}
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
      </div>

      <div className="nav-sidebar-scroll">
        {!state.hasAgentRecords || state.groups.length === 0 ? (
          <div className="nav-empty-text">{state.labels.noAgentRecords}</div>
        ) : (
          <div className="nav-groups">
            {state.groups.map((group) => (
              <div key={group.key} className="nav-group">
                <div className="nav-group-header">
                  <button
                    type="button"
                    className="nav-group-toggle"
                    title={group.workspacePath || group.title}
                    onClick={() => call("sidebar.toggleGroup", { groupKey: group.key })}
                  >
                    {group.isExpanded ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
                    {group.isExpanded ? <FolderOpen size={14} /> : <Folder size={14} />}
                    <span className="nav-group-title">{group.title}</span>
                    {group.hasRunningSessions ? <span className="nav-running-dot" /> : null}
                  </button>
                  {group.hasWorkspace ? (
                    <button
                      type="button"
                      className="nav-mini-btn"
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
                        className={`nav-session-row${item.isActive ? " is-active" : ""}`}
                      >
                        <button
                          type="button"
                          className="nav-session-main"
                          title={item.statusText || item.title}
                          onClick={() => call("sidebar.loadSession", { sessionId: item.id })}
                        >
                          {item.isRunning ? <span className="nav-running-dot" /> : null}
                          <div className="nav-session-text">
                            <div className="nav-session-title">{item.title}</div>
                            {item.metaText ? (
                              <div className="nav-session-meta">{item.metaText}</div>
                            ) : null}
                          </div>
                        </button>
                        <div className="nav-session-actions">
                          {item.isRunning ? (
                            <button
                              type="button"
                              className="nav-mini-btn is-danger"
                              title="Stop"
                              aria-label={`Stop ${item.title}`}
                              onClick={() => call("sidebar.stopSession", { sessionId: item.id })}
                            >
                              <Square size={11} fill="currentColor" />
                            </button>
                          ) : null}
                          <button
                            type="button"
                            className="nav-mini-btn"
                            title="Delete"
                            aria-label={`Delete ${item.title}`}
                            onClick={() => call("sidebar.deleteSession", { sessionId: item.id })}
                          >
                            <Trash2 size={12} />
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
                          call("sidebar.queueSave", { queueId: q.queueId, text: queueDraft });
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
                        call("sidebar.queueSave", { queueId: q.queueId, text: queueDraft });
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
                      onClick={() => call("sidebar.queueRemove", { queueId: q.queueId })}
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

      {state.showTaskPanel && state.tasks.length > 0 ? (
        <div className="nav-section-card">
          <div className="nav-section-header">
            <span>Tasks</span>
            <button
              type="button"
              className="nav-mini-btn"
              title="Clear task plan"
              onClick={() => call("sidebar.deleteTaskPlan")}
            >
              <Trash2 size={12} />
            </button>
          </div>
          <div className="nav-tasks-list">
            {state.tasks.map((task) => {
              const s = task.status.toLowerCase();
              const isDone = s === "completed";
              const isActive = s === "in_progress" || s === "inprogress";
              return (
                <div key={task.id} className={`nav-task-row${isDone ? " is-done" : ""}`}>
                  {isDone ? (
                    <CheckCircle2 size={12} />
                  ) : isActive ? (
                    <Loader2 size={12} className="spin" />
                  ) : (
                    <Circle size={12} />
                  )}
                  <span className="nav-task-title">{task.title}</span>
                </div>
              );
            })}
          </div>
        </div>
      ) : null}

      <div className="nav-tools-section">
        <button
          type="button"
          className="nav-more-btn"
          onClick={() => call("sidebar.toggleToolsNav")}
        >
          {state.isToolsNavExpanded ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
          <span>{state.labels.more}</span>
        </button>
        {state.isToolsNavExpanded ? (
          <div className="nav-tools-list">
            <button
              type="button"
              className="nav-primary-btn"
              onClick={() => call("sidebar.navigate", { target: "Knowledge" })}
            >
              <BookOpen size={14} />
              <span>{state.labels.knowledge}</span>
            </button>
            <button
              type="button"
              className="nav-primary-btn"
              onClick={() => call("sidebar.navigate", { target: "Schedule" })}
            >
              <CalendarClock size={14} />
              <span>{state.labels.schedule}</span>
            </button>
            <button
              type="button"
              className="nav-primary-btn"
              onClick={() => call("sidebar.navigate", { target: "Teams" })}
            >
              <Users size={14} />
              <span>{state.labels.teams}</span>
            </button>
          </div>
        ) : null}
      </div>

      <div className="nav-account-bar">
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
        <button
          type="button"
          className="nav-icon-btn"
          title={state.labels.settingsTooltip}
          aria-label={state.labels.settingsTooltip}
          onClick={() => call("sidebar.navigate", { target: "Settings" })}
        >
          <Settings size={15} />
        </button>
      </div>
    </aside>
  );
}
