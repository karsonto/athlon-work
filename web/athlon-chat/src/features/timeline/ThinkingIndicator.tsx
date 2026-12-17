import { ThinkingOrbIcon } from "./icons/ThinkingOrbIcon";
import { t } from "../../utils/i18n";

/** Standalone "Thinking…" row shown while the model is busy before turn activity lands. */
export function ThinkingIndicator() {
  return (
    <div className="message-row assistant thinking-indicator" data-testid="thinking-indicator">
      <ThinkingOrbIcon />
      <span className="thinking-indicator-text">
        {t("thinking", "Thinking").replace(/[.…]+$/u, "")}
      </span>
    </div>
  );
}
