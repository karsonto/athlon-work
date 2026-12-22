import { useEffect, useMemo, useState } from "react";
import {
  Check,
  CheckCircle2,
  ChevronDown,
  Circle,
  Edit3,
  Loader2,
  MessageCircleQuestion,
  Trash2,
  X,
} from "lucide-react";
import {
  type DebugBarState,
  type PlanBarState,
  type QuestionBarState,
  type QueuedTurnItem,
  type SessionTaskItem,
} from "./composerStore";
import { ipcClient } from "../../protocol/ipc";
import { t } from "../../utils/i18n";

export function DebugActionBar({ state }: { state: DebugBarState }) {
  if (!state.visible) return null;
  const invoke = (action: string) => {
    void ipcClient.invoke("composer.debugAction", { action }).catch(() => {});
  };
  return (
    <div className="composer-action-bar debug-bar">
      <span className="composer-action-bar-text">{state.statusText || "Debug"}</span>
      <div className="composer-action-bar-actions">
        {state.canReproduced ? (
          <button type="button" className="composer-pill-btn" onClick={() => invoke("reproduced")}>
            Reproduced
          </button>
        ) : null}
        {state.canStartFix ? (
          <button
            type="button"
            className="composer-pill-btn primary"
            onClick={() => invoke("startFix")}
          >
            Start Fix
          </button>
        ) : null}
        {state.canReanalyze ? (
          <button type="button" className="composer-pill-btn" onClick={() => invoke("reanalyze")}>
            Reanalyze
          </button>
        ) : null}
        {state.canNotFixed ? (
          <button type="button" className="composer-pill-btn" onClick={() => invoke("notFixed")}>
            Not Fixed
          </button>
        ) : null}
        {state.canMarkFixed ? (
          <button
            type="button"
            className="composer-pill-btn primary"
            onClick={() => invoke("fixed")}
          >
            Verified Fixed
          </button>
        ) : null}
      </div>
    </div>
  );
}

export function PlanActionBar({ state }: { state: PlanBarState }) {
  if (!state.visible) return null;
  const invoke = (action: string) => {
    void ipcClient.invoke("composer.planAction", { action }).catch(() => {});
  };
  return (
    <div className="composer-action-bar plan-bar">
      <div className="composer-action-bar-text">
        {state.title ? <strong>{state.title}</strong> : null}
        {state.statusText ? <span className="composer-action-sub"> {state.statusText}</span> : null}
      </div>
      <div className="composer-action-bar-actions">
        {state.isRevising ? (
          <button type="button" className="composer-pill-btn" onClick={() => invoke("cancelRevise")}>
            Cancel Revise
          </button>
        ) : state.canRevise ? (
          <button type="button" className="composer-pill-btn" onClick={() => invoke("revise")}>
            Revise
          </button>
        ) : null}
        {state.canBuild ? (
          <button
            type="button"
            className="composer-pill-btn primary"
            onClick={() => invoke("build")}
          >
            Build
          </button>
        ) : null}
      </div>
    </div>
  );
}

export function QuestionBar({ state }: { state: QuestionBarState }) {
  const [selections, setSelections] = useState<Record<string, string[]>>({});
  const [freeText, setFreeText] = useState("");
  const [entered, setEntered] = useState(false);

  useEffect(() => {
    if (!state.visible) {
      setSelections({});
      setFreeText("");
      setEntered(false);
      return;
    }
    const next: Record<string, string[]> = {};
    for (const q of state.questions) {
      next[q.id] = q.options.filter((o) => o.selected).map((o) => o.id);
    }
    setSelections(next);
    setEntered(false);
    const raf = requestAnimationFrame(() => {
      requestAnimationFrame(() => setEntered(true));
    });
    return () => cancelAnimationFrame(raf);
  }, [state.visible, state.questions]);

  if (!state.visible || state.questions.length === 0) return null;

  const toggleOption = (qId: string, optId: string, allowMultiple: boolean) => {
    setSelections((prev) => {
      const curr = prev[qId] || [];
      if (allowMultiple) {
        const exists = curr.includes(optId);
        return { ...prev, [qId]: exists ? curr.filter((x) => x !== optId) : [...curr, optId] };
      }
      return { ...prev, [qId]: curr[0] === optId ? [] : [optId] };
    });
  };

  const handleSubmit = () => {
    void ipcClient
      .invoke("composer.questionSubmit", { selections, freeText })
      .catch(() => {});
  };

  const handleCancel = () => {
    void ipcClient.invoke("composer.questionCancel").catch(() => {});
  };

  return (
    <div
      className={`ask-user-bubble${entered ? " is-entered" : ""}`}
      role="region"
      aria-label={t("askUserTitle", "模型提问")}
    >
      <div className="ask-user-bubble-glow" aria-hidden="true" />
      <header className="ask-user-bubble-header">
        <span className="ask-user-bubble-icon" aria-hidden="true">
          <MessageCircleQuestion size={15} />
          <span className="ask-user-bubble-pulse" />
        </span>
        <div className="ask-user-bubble-heading">
          <span className="ask-user-bubble-title">{t("askUserTitle", "模型提问")}</span>
          {state.questions.length > 1 ? (
            <span className="ask-user-bubble-hint">{state.questions.length}</span>
          ) : null}
        </div>
      </header>

      <div className="ask-user-bubble-body">
        {state.questions.map((q, qIndex) => {
          const picked = selections[q.id] || [];
          return (
            <div
              key={q.id}
              className="ask-user-question"
              style={{ ["--ask-stagger" as string]: String(qIndex) }}
            >
              <div className="ask-user-prompt">{q.prompt}</div>
              {q.options.length > 0 ? (
                <div className="ask-user-options" role="group">
                  {q.options.map((opt, optIndex) => {
                    const active = picked.includes(opt.id);
                    return (
                      <button
                        key={opt.id}
                        type="button"
                        className={`ask-user-option${active ? " is-selected" : ""}`}
                        style={{ ["--ask-opt-stagger" as string]: String(optIndex) }}
                        aria-pressed={active}
                        onClick={() => toggleOption(q.id, opt.id, Boolean(q.allowMultiple))}
                      >
                        <span className="ask-user-option-check" aria-hidden="true">
                          {active ? <Check size={12} strokeWidth={2.6} /> : null}
                        </span>
                        <span className="ask-user-option-label">{opt.label}</span>
                      </button>
                    );
                  })}
                </div>
              ) : null}
            </div>
          );
        })}

        {state.showFreeText ? (
          <input
            type="text"
            className="ask-user-notes"
            value={freeText}
            onChange={(e) => setFreeText(e.target.value)}
            placeholder={t("askUserNotes", "可选：补充说明")}
            onKeyDown={(e) => {
              if (e.key === "Enter" && !e.nativeEvent.isComposing) {
                e.preventDefault();
                handleSubmit();
              }
            }}
          />
        ) : null}
      </div>

      <footer className="ask-user-bubble-footer">
        <button type="button" className="ask-user-btn" onClick={handleCancel}>
          {t("askUserCancel", "取消")}
        </button>
        <button type="button" className="ask-user-btn is-primary" onClick={handleSubmit}>
          {t("askUserSubmit", "提交")}
        </button>
      </footer>
    </div>
  );
}

export function TaskPanelBar({
  tasks,
  visible,
}: {
  tasks: SessionTaskItem[];
  visible: boolean;
}) {
  // Default folded: the header summary (done/total · active task) stays visible,
  // so a restart or a new session does not push the timeline up with a full plan.
  const [expanded, setExpanded] = useState(false);

  const { doneCount, activeTitle } = useMemo(() => {
    let done = 0;
    let active: string | null = null;
    for (const task of tasks) {
      const status = task.status.toLowerCase();
      if (status === "completed") done++;
      else if (
        !active &&
        (status === "in_progress" || status === "inprogress")
      ) {
        active = task.title;
      }
    }
    return { doneCount: done, activeTitle: active };
  }, [tasks]);

  if (!visible || tasks.length === 0) return null;

  const summary =
    activeTitle && !expanded
      ? `${doneCount}/${tasks.length} · ${activeTitle}`
      : `${doneCount}/${tasks.length}`;

  return (
    <div className={`composer-task-panel${expanded ? " is-expanded" : " is-collapsed"}`}>
      <div className="composer-task-header">
        <button
          type="button"
          className="composer-task-toggle"
          aria-expanded={expanded}
          aria-label={expanded ? "Collapse tasks" : "Expand tasks"}
          onClick={() => setExpanded((prev) => !prev)}
        >
          <ChevronDown size={13} className="composer-task-chevron" aria-hidden="true" />
          <span className="composer-task-header-title">Tasks</span>
          <span className="composer-task-summary">{summary}</span>
        </button>
        <button
          type="button"
          className="composer-icon-btn"
          title="Clear task plan"
          aria-label="Clear task plan"
          onClick={() => void ipcClient.invoke("composer.deleteTaskPlan").catch(() => {})}
        >
          <Trash2 size={12} />
        </button>
      </div>
      {expanded ? (
        <div className="composer-task-list">
          {tasks.map((task) => {
            const status = task.status.toLowerCase();
            const isDone = status === "completed";
            const isActive = status === "in_progress" || status === "inprogress";
            return (
              <div key={task.id} className={`composer-task-row${isDone ? " is-done" : ""}`}>
                {isDone ? (
                  <CheckCircle2 size={13} className="task-icon done" />
                ) : isActive ? (
                  <Loader2 size={13} className="task-icon active spin" />
                ) : (
                  <Circle size={13} className="task-icon pending" />
                )}
                <span className="composer-task-title">{task.title}</span>
              </div>
            );
          })}
        </div>
      ) : null}
    </div>
  );
}

export function QueuedTurnsBar({ turns }: { turns: QueuedTurnItem[] }) {
  const [editingId, setEditingId] = useState<string | null>(null);
  const [draft, setDraft] = useState("");

  if (turns.length === 0) return null;

  return (
    <div className="composer-queue-bar">
      {turns.map((turn) => {
        const isEditing = editingId === turn.queueId;
        return (
          <div key={turn.queueId} className="composer-queue-row">
            {isEditing ? (
              <>
                <input
                  type="text"
                  className="composer-queue-input"
                  value={draft}
                  onChange={(e) => setDraft(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" && !e.nativeEvent.isComposing) {
                      e.preventDefault();
                      void ipcClient
                        .invoke("composer.queueSave", { queueId: turn.queueId, text: draft })
                        .catch(() => {});
                      setEditingId(null);
                    } else if (e.key === "Escape") {
                      setEditingId(null);
                    }
                  }}
                />
                <button
                  type="button"
                  className="composer-icon-btn"
                  title="Save"
                  onClick={() => {
                    void ipcClient
                      .invoke("composer.queueSave", { queueId: turn.queueId, text: draft })
                      .catch(() => {});
                    setEditingId(null);
                  }}
                >
                  <Check size={13} />
                </button>
                <button
                  type="button"
                  className="composer-icon-btn"
                  title="Cancel"
                  onClick={() => setEditingId(null)}
                >
                  <X size={13} />
                </button>
              </>
            ) : (
              <>
                <span className="composer-queue-badge">Queued</span>
                <span className="composer-queue-text">
                  {turn.text || (turn.imageCount > 0 ? `[${turn.imageCount} image(s)]` : "")}
                </span>
                <button
                  type="button"
                  className="composer-icon-btn"
                  title="Edit"
                  onClick={() => {
                    setEditingId(turn.queueId);
                    setDraft(turn.text);
                  }}
                >
                  <Edit3 size={13} />
                </button>
                <button
                  type="button"
                  className="composer-icon-btn"
                  title="Remove"
                  onClick={() => {
                    void ipcClient
                      .invoke("composer.queueRemove", { queueId: turn.queueId })
                      .catch(() => {});
                  }}
                >
                  <Trash2 size={13} />
                </button>
              </>
            )}
          </div>
        );
      })}
    </div>
  );
}
