import { memo } from "react";
import { Check, MessageCircleReply } from "lucide-react";
import {
  type ClarificationAnswers,
} from "../utils/clarificationAnswers";
import { t } from "../utils/i18n";

export const ClarificationAnswerBubble = memo(function ClarificationAnswerBubble({
  data,
}: {
  data: ClarificationAnswers;
}) {
  return (
    <div
      className="clarification-answer-bubble"
      role="group"
      aria-label={t("clarifyAnswerTitle", "Clarification answers")}
    >
      <header className="clarification-answer-header">
        <span className="clarification-answer-icon" aria-hidden="true">
          <MessageCircleReply size={14} />
        </span>
        <span className="clarification-answer-title">
          {t("clarifyAnswerTitle", "Clarification answers")}
        </span>
        <span className="clarification-answer-badge" aria-hidden="true">
          <Check size={11} strokeWidth={2.8} />
        </span>
      </header>

      <div className="clarification-answer-body">
        {data.items.map((item, index) => (
          <div
            key={`${item.prompt}-${index}`}
            className="clarification-answer-item"
            style={{ ["--clarify-stagger" as string]: String(index) }}
          >
            <div className="clarification-answer-prompt">{item.prompt}</div>
            {item.unanswered ? (
              <span className="clarification-answer-empty">
                {t("clarifyAnswerUnanswered", "No option selected")}
              </span>
            ) : (
              <div className="clarification-answer-chips">
                {item.answers.map((answer) => (
                  <span key={answer} className="clarification-answer-chip">
                    <Check size={11} strokeWidth={2.6} aria-hidden="true" />
                    <span>{answer}</span>
                  </span>
                ))}
              </div>
            )}
          </div>
        ))}

        {data.notes ? (
          <div className="clarification-answer-notes">
            <div className="clarification-answer-notes-label">
              {t("clarifyAnswerNotes", "Additional notes")}
            </div>
            <div className="clarification-answer-notes-text">{data.notes}</div>
          </div>
        ) : null}
      </div>
    </div>
  );
});
