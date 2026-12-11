import { useEffect, useSyncExternalStore } from "react";
import { App } from "../../App";
import { ipcClient } from "../../protocol/ipc";
import { composerStore } from "../../state/composerStore";
import { layoutStore, type LayoutStateSnapshot } from "../../state/layoutStore";
import { editorStore } from "../../state/editorStore";
import { sidebarStore } from "../../state/sidebarStore";
import { workspaceStore } from "../../state/workspaceStore";
import { ComposerDock } from "../composer/ComposerDock";
import { EditorPane } from "../editor/EditorPane";
import { NavigationSidebar } from "../sidebar/NavigationSidebar";
import { WorkspacePane } from "../workspace/WorkspacePane";
import { ShellLayout } from "./ShellLayout";

/**
 * Unified shell rendered inside the single WebView: navigation sidebar, chat column and
 * workspace pane. Mode, visibility and widths come from the host (layout topic); drag results
 * are sent back so the host can persist them.
 */
export function ShellApp() {
  const layout = useSyncExternalStore(layoutStore.subscribe, layoutStore.getSnapshot, layoutStore.getSnapshot);
  const sidebar = useSyncExternalStore(sidebarStore.subscribe, sidebarStore.getSnapshot, sidebarStore.getSnapshot);
  const workspace = useSyncExternalStore(workspaceStore.subscribe, workspaceStore.getSnapshot, workspaceStore.getSnapshot);
  const composer = useSyncExternalStore(composerStore.subscribe, composerStore.getSnapshot, composerStore.getSnapshot);
  const editor = useSyncExternalStore(editorStore.subscribe, editorStore.getSnapshot, editorStore.getSnapshot);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<LayoutStateSnapshot>>("shell.getLayout")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          layoutStore.applyPatch(1, snap);
        }
      })
      .catch(() => {});
  }, []);

  const chatMode = layout.mode === "chat";
  const workspaceVisible = chatMode && layout.workspaceVisible && workspace.enabled;
  const maximized = workspaceVisible && layout.workspaceMaximized;

  // Maximized workspace replaces the floating WPF composer overlay: the composer sits under it.
  const workspaceNode = maximized ? (
    <div className="shell-maximized-workspace">
      <WorkspacePane />
      <ComposerDock state={composer} />
    </div>
  ) : (
    <WorkspacePane />
  );

  const chatNode = editor.hasOpenTabs ? (
    <div className="shell-chat-with-editor">
      <div className="shell-chat-column">
        <App />
      </div>
      <EditorPane />
    </div>
  ) : (
    <App />
  );

  return (
    <ShellLayout
      sidebar={<NavigationSidebar />}
      chat={chatNode}
      workspace={workspaceNode}
      sidebarVisible={layout.sidebarVisible && sidebar.isNavigationSidebarVisible !== false}
      sidebarWidth={layout.sidebarWidth}
      chatVisible={chatMode}
      workspaceVisible={workspaceVisible}
      workspaceWidth={layout.workspaceWidth}
      workspaceMaximized={maximized}
      onSidebarWidthChange={(width) => layoutStore.setSidebarWidth(width)}
      onWorkspaceWidthChange={(width) => layoutStore.setWorkspaceWidth(width)}
      onSidebarResizeEnd={(width) =>
        void ipcClient.invoke("shell.setLayout", { sidebarWidth: width, commit: true }).catch(() => {})
      }
      onWorkspaceResizeEnd={(width) =>
        void ipcClient.invoke("shell.setLayout", { workspaceWidth: width, commit: true }).catch(() => {})
      }
    />
  );
}
