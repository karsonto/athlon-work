import { memo, useState } from "react";
import { type PlanClarifyEntry, type PlanReadyEntry } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { ipcClient } from "../../protocol/ipc";
import { ComposerMethods } from "../../protocol/methods";
import { t } from "../../utils/i18n";
import { MarkdownContent } from "./MarkdownContent";

export const PlanClarifyCard = memo(function PlanClarifyCard({
  entry,
}: {
  entry: PlanClarifyEntry;
}) {
  const [selected, setSelected] = useState<Record<string, string[]>>({});
  const [notes, setNotes] = useState("");
  const [submitted, setSubmitted] = useState(entry.resolved);

  const toggleOption = (qId: string, optId: string, allowMultiple?: boolean) => {
    if (entry.resolved || submitted) return;
    setSelected((prev) => {
      const cur = prev[qId] || [];
      if (allowMultiple) {
        return {
          ...prev,
          [qId]: cur.includes(optId) ? cur.filter((x) => x !== optId) : [...cur, optId],
        };
      }
      return { ...prev, [qId]: [optId] };
    });
  };

  const handleSubmit = () => {
    setSubmitted(true);
    void ipcClient
      .invoke(ComposerMethods.QuestionSubmit, {
        selections: selected,
        freeText: notes.trim(),
      })
      .catch(() => {});
  };

  const isDone = entry.resolved || submitted;

  return (
    <div className="message-row assistant plan-row">
      <div className="plan-clarify-card" data-request-id={entry.requestId}>
        <div className="plan-card-title">
          {t("planClarifyTitle", "Clarification Questions")}
        </div>
        <div className="plan-clarify-questions">
          {entry.questions.map((q) => {
            const activeIds = (isDone ? entry.answers?.[q.id] : selected[q.id]) || [];
            return (
              <div key={q.id} className="plan-clarify-question">
                <div className="plan-clarify-prompt">{q.question}</div>
                {q.options && q.options.length > 0 ? (
                  <div className="plan-clarify-options">
                    {q.options.map((opt) => {
                      const active = activeIds.includes(opt.id);
                      return (
                        <button
                          key={opt.id}
                          type="button"
                          disabled={isDone}
                          className={`plan-clarify-option${active ? " selected" : ""}`}
                          onClick={() => toggleOption(q.id, opt.id, q.allowMultiple)}
                        >
                          <span className="plan-clarify-opt-label">{opt.label}</span>
                          {opt.description ? (
                            <span className="plan-clarify-opt-desc">{opt.description}</span>
                          ) : null}
                        </button>
                      );
                    })}
                  </div>
                ) : null}
              </div>
            );
          })}
        </div>

        {!isDone ? (
          <>
            <textarea
              className="plan-clarify-notes"
              placeholder={t("planClarifyNotes", "Additional notes (optional)…")}
              value={notes}
              onChange={(e) => setNotes(e.target.value)}
              rows={2}
            />
            <div className="plan-card-actions">
              <button type="button" className="plan-btn primary" onClick={handleSubmit}>
                {t("planClarifySubmit", "Submit")}
              </button>
            </div>
          </>
        ) : (
          <div className="plan-clarify-answered">
            <span className="plan-clarify-answered-badge">
              {t("planClarifyAnswered", "Answered")}
            </span>
            <div className="plan-clarify-answered-list">
              {entry.questions.map((q) => {
                const ids = entry.answers?.[q.id] || [];
                const labels = (q.options || [])
                  .filter((opt) => ids.includes(opt.id))
                  .map((opt) => opt.label);
                if (labels.length === 0) return null;
                return (
                  <div key={q.id} className="plan-clarify-answered-row">
                    <span className="plan-clarify-answered-prompt">{q.question}</span>
                    <div className="plan-clarify-answered-chips">
                      {labels.map((label) => (
                        <span key={label} className="plan-clarify-answered-chip">
                          {label}
                        </span>
                      ))}
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        )}
      </div>
    </div>
  );
});

export const PlanReadyCard = memo(function PlanReadyCard({
  entry,
  themeVersion,
}: {
  entry: PlanReadyEntry;
  themeVersion: number;
}) {
  const todos = entry.todos?.filter((t) => t.content.trim().length > 0) ?? [];
  const canAct = Boolean(entry.canAct) && !entry.built;

  return (
    <div className="message-row assistant plan-row">
      <div
        className={`plan-ready-card${entry.built ? " is-built" : ""}${canAct ? "" : " is-locked"}`}
        data-run-id={entry.runId}
      >
        <div className="plan-card-header">
          <div className="plan-card-title">
            {entry.title || t("planReadyTitle", "Plan Ready")}
          </div>
          {entry.built ? (
            <span className="plan-built-badge">{t("planBuilt", "Built")}</span>
          ) : null}
        </div>
        <MarkdownContent
          content={entry.markdown}
          themeVersion={themeVersion}
          className="plan-ready-body"
        />
        {todos.length > 0 ? (
          <div className="plan-todos">
            <div className="plan-todos-heading">{t("planTodosHeading", "Todos")}</div>
            <ul className="plan-todos-list">
              {todos.map((todo) => (
                <li key={todo.id || todo.content} className="plan-todo-item">
                  {todo.content}
                </li>
              ))}
            </ul>
          </div>
        ) : null}
        {canAct ? (
          <div className="plan-card-actions">
            <button
              type="button"
              className="plan-btn secondary"
              onClick={() => postToHost({ type: "planRevise", runId: entry.runId })}
            >
              {t("planRevise", "Revise")}
            </button>
            <button
              type="button"
              className="plan-btn primary"
              onClick={() => postToHost({ type: "planBuild", runId: entry.runId })}
            >
              {t("planBuild", "Build")}
            </button>
          </div>
        ) : null}
      </div>
    </div>
  );
});
