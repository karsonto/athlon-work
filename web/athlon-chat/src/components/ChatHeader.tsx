import { Moon, PanelLeft, PanelRight, Sun } from "lucide-react";
import { type ComposerStateSnapshot } from "../state/composerStore";
import { ipcClient } from "../protocol/ipc";

export function ChatHeader({ state }: { state: ComposerStateSnapshot }) {
  if (!state.enabled) return null;

  return (
    <header className="chat-header">
      <div className="chat-header-left">
        {!state.isNavigationSidebarVisible ? (
          <button
            type="button"
            className="chat-header-btn"
            title={state.navigationSidebarToggleTooltip || "Show sidebar"}
            aria-label={state.navigationSidebarToggleTooltip || "Show sidebar"}
            onClick={() => void ipcClient.invoke("shell.toggleNavigationSidebar").catch(() => {})}
          >
            <PanelLeft size={16} />
          </button>
        ) : null}
        {state.hasChatMessages && state.currentSessionTitle ? (
          <h2 className="chat-header-title" title={state.currentSessionTitle}>
            {state.currentSessionTitle}
          </h2>
        ) : null}
      </div>

      <div className="chat-header-right">
        <button
          type="button"
          className="chat-header-btn"
          title={state.themeToggleTooltip || "Toggle theme"}
          aria-label={state.themeToggleTooltip || "Toggle theme"}
          onClick={() => void ipcClient.invoke("shell.toggleTheme").catch(() => {})}
        >
          {state.isDarkTheme ? <Sun size={16} /> : <Moon size={16} />}
        </button>
        <button
          type="button"
          className={`chat-header-btn${state.isContextSidebarVisible ? " is-active" : ""}`}
          title={state.contextSidebarToggleTooltip || "Toggle workspace panel"}
          aria-label={state.contextSidebarToggleTooltip || "Toggle workspace panel"}
          onClick={() => void ipcClient.invoke("shell.toggleContextSidebar").catch(() => {})}
        >
          <PanelRight size={16} />
        </button>
      </div>
    </header>
  );
}
