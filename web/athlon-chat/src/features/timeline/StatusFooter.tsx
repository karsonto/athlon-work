import { type ComposerStateSnapshot } from "../composer/composerStore";

export function StatusFooter({ state }: { state: ComposerStateSnapshot }) {
  if (!state.enabled) return null;
  if (!state.localModelStatus && !state.modelName && !state.logsPath) return null;

  return (
    <footer className="chat-status-footer">
      <div className="chat-footer-left">
        {state.localModelStatus ? (
          <span className="chat-footer-status">
            <span className="chat-footer-dot" />
            {state.localModelStatus}
          </span>
        ) : null}
      </div>
      <div className="chat-footer-center">
        {state.modelName ? <span>{state.modelName}</span> : null}
        {state.sessionUsageLine ? (
          <span className="chat-footer-usage">{state.sessionUsageLine}</span>
        ) : null}
      </div>
      <div className="chat-footer-right" title={state.logsPath}>
        {state.logsPath ? `Logs: ${state.logsPath}` : null}
      </div>
    </footer>
  );
}
