import { useEffect, useSyncExternalStore } from "react";
import { App } from "../timeline/App";
import { postToHost } from "../../protocol/bridge";
import { ipcClient } from "../../protocol/ipc";
import { editorStore } from "../editor/editorStore";
import { layoutStore, type LayoutStateSnapshot } from "./layoutStore";
import { requestOverlayDismiss } from "./overlayDismiss";
import { sidebarStore } from "./sidebarStore";
import { CaptureWindowModal } from "../capture/CaptureWindowModal";
import { EditorPane } from "../editor/EditorPane";
import { ErrorBanner } from "../composer/ErrorBanner";
import { KnowledgePage } from "../knowledge/KnowledgePage";
import { RecordWindowEngine } from "../record/RecordWindowEngine";
import { SettingsPage } from "../settings/SettingsPage";
import { useUiFontSize } from "../settings/useUiFontSize";
import { NavigationSidebar } from "./NavigationSidebar";
import { SkillHubPage } from "../skillhub/SkillHubPage";
import { TeamsPage } from "../teams/TeamsPage";
import { ModelSetupPrompt } from "./ModelSetupPrompt";
import { ShellLayout } from "./ShellLayout";
import { SoftwareUpdateModal } from "./SoftwareUpdateModal";

/**
 * Unified shell for the chat WebView: React navigation sidebar + page content
 * (Chat / SkillHub / Settings / Knowledge / Teams).
 *
 * Workspace tools stay native WPF (`WorkspacePaneView`). Pass `workspace={null}` on purpose —
 * React `WorkspacePane` is WIP and must not be dual-wired in production until P1.
 */
export function ShellApp() {
  const layout = useSyncExternalStore(layoutStore.subscribe, layoutStore.getSnapshot, layoutStore.getSnapshot);
  const sidebar = useSyncExternalStore(sidebarStore.subscribe, sidebarStore.getSnapshot, sidebarStore.getSnapshot);
  const editor = useSyncExternalStore(editorStore.subscribe, editorStore.getSnapshot, editorStore.getSnapshot);
  useUiFontSize();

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

  // WPF ContextMenus / workspace popups live outside the WebView HWND, so a click
  // inside the React shell would otherwise leave them open.
  useEffect(() => {
    const onPointerDown = () => {
      void ipcClient.invoke("shell.dismissNativeMenus").catch(() => {});
    };
    document.addEventListener("pointerdown", onPointerDown);
    return () => document.removeEventListener("pointerdown", onPointerDown);
  }, []);

  useEffect(() => {
    return ipcClient.subscribeEvent("shell.dismissOverlays", () => {
      requestOverlayDismiss();
    });
  }, []);

  // Tell the host the React shell has committed a frame so it can maximize safely.
  // NavigationCompleted alone is too early and blacks out WebView2 under WindowStyle=None.
  useEffect(() => {
    let cancelled = false;
    const notifyPainted = () => {
      if (!cancelled) {
        postToHost({ type: "shellPainted" });
      }
    };
    const outer = requestAnimationFrame(() => {
      requestAnimationFrame(notifyPainted);
    });
    return () => {
      cancelled = true;
      cancelAnimationFrame(outer);
    };
  }, []);

  const contentVisible = layout.mode === "chat";
  const page = layout.page;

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

  let contentNode = chatNode;
  if (page === "SkillHub") contentNode = <SkillHubPage />;
  else if (page === "Knowledge") contentNode = <KnowledgePage />;
  else if (page === "Teams") contentNode = <TeamsPage />;
  // Settings opens as an overlay modal (chat stays underneath).

  return (
    <div className="shell-app-root">
      <ShellLayout
        sidebar={<NavigationSidebar />}
        chat={contentNode}
        workspace={null}
        sidebarVisible={layout.sidebarVisible && sidebar.isNavigationSidebarVisible !== false}
        sidebarWidth={layout.sidebarWidth}
        chatVisible={contentVisible}
        workspaceVisible={false}
        workspaceWidth={layout.workspaceWidth}
        workspaceMaximized={false}
        onSidebarWidthChange={(width) => layoutStore.setSidebarWidth(width)}
        onWorkspaceWidthChange={() => {}}
        onSidebarResizeEnd={(width) =>
          void ipcClient.invoke("shell.setLayout", { sidebarWidth: width, commit: true }).catch(() => {})
        }
      />
      <ModelSetupPrompt />
      <SoftwareUpdateModal />
      <ErrorBanner />
      <CaptureWindowModal />
      <RecordWindowEngine />
      {page === "Settings" ? <SettingsPage /> : null}
    </div>
  );
}
