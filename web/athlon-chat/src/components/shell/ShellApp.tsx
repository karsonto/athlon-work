import { useEffect, useSyncExternalStore } from "react";
import { App } from "../../App";
import { ipcClient } from "../../protocol/ipc";
import { editorStore } from "../../state/editorStore";
import { layoutStore, type LayoutStateSnapshot } from "../../state/layoutStore";
import { sidebarStore } from "../../state/sidebarStore";
import { EditorPane } from "../editor/EditorPane";
import { ErrorBanner } from "../ErrorBanner";
import { NavigationSidebar } from "../sidebar/NavigationSidebar";
import { ShellLayout } from "./ShellLayout";

/**
 * Unified shell for the chat WebView: React navigation sidebar + chat (+ optional editor).
 * The right workspace tools pane stays native WPF (Files / Skills / Browser / Terminal / Changes).
 */
export function ShellApp() {
  const layout = useSyncExternalStore(layoutStore.subscribe, layoutStore.getSnapshot, layoutStore.getSnapshot);
  const sidebar = useSyncExternalStore(sidebarStore.subscribe, sidebarStore.getSnapshot, sidebarStore.getSnapshot);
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
    <div className="shell-app-root">
      <ShellLayout
        sidebar={<NavigationSidebar />}
        chat={chatNode}
        workspace={null}
        sidebarVisible={layout.sidebarVisible && sidebar.isNavigationSidebarVisible !== false}
        sidebarWidth={layout.sidebarWidth}
        chatVisible={chatMode}
        workspaceVisible={false}
        workspaceWidth={layout.workspaceWidth}
        workspaceMaximized={false}
        onSidebarWidthChange={(width) => layoutStore.setSidebarWidth(width)}
        onWorkspaceWidthChange={() => {}}
        onSidebarResizeEnd={(width) =>
          void ipcClient.invoke("shell.setLayout", { sidebarWidth: width, commit: true }).catch(() => {})
        }
      />
      <ErrorBanner />
    </div>
  );
}
