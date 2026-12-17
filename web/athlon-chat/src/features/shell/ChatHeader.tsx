import { Moon, PanelLeft, PanelRight, Sun } from "lucide-react";
import { type ComposerStateSnapshot } from "../composer/composerStore";
import { type LayoutStateSnapshot } from "./layoutStore";
import { ipcClient } from "../../protocol/ipc";

export function ChatHeader({
  composer,
  layout,
}: {
  composer: ComposerStateSnapshot;
  layout: LayoutStateSnapshot;
}) {
  if (!composer.enabled) return null;

  return (
    <header className="chat-header">
      <div className="chat-header-left">
        {!layout.sidebarVisible ? (
          <button
            type="button"
            className="chat-header-btn"
            title={layout.navigationSidebarToggleTooltip || "Show sidebar"}
            aria-label={layout.navigationSidebarToggleTooltip || "Show sidebar"}
            onClick={() => void ipcClient.invoke("shell.toggleNavigationSidebar").catch(() => {})}
          >
            <PanelLeft size={16} />
          </button>
        ) : null}
        {composer.hasChatMessages && composer.currentSessionTitle ? (
          <h2 className="chat-header-title" title={composer.currentSessionTitle}>
            {composer.currentSessionTitle}
          </h2>
        ) : null}
      </div>

      <div className="chat-header-right">
        <button
          type="button"
          className="chat-header-btn"
          title={layout.themeToggleTooltip || "Toggle theme"}
          aria-label={layout.themeToggleTooltip || "Toggle theme"}
          onClick={() => void ipcClient.invoke("shell.toggleTheme").catch(() => {})}
        >
          {layout.isDarkTheme ? <Sun size={16} /> : <Moon size={16} />}
        </button>
        <button
          type="button"
          className={`chat-header-btn${layout.workspaceVisible ? " is-active" : ""}`}
          title={layout.contextSidebarToggleTooltip || "Toggle workspace panel"}
          aria-label={layout.contextSidebarToggleTooltip || "Toggle workspace panel"}
          onClick={() => void ipcClient.invoke("shell.toggleContextSidebar").catch(() => {})}
        >
          <PanelRight size={16} />
        </button>
      </div>
    </header>
  );
}
