import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./styles/chat.css";
import { App } from "./App";
import { NavigationSidebar } from "./components/sidebar/NavigationSidebar";
import { WorkspacePane } from "./components/workspace/WorkspacePane";
import { ShellApp } from "./components/shell/ShellApp";
import { installHostBridge } from "./protocol/bridge";

installHostBridge();

const rootEl = document.getElementById("chat-root");
if (rootEl) {
  const viewMode = window.__chatView;
  createRoot(rootEl).render(
    <StrictMode>
      {viewMode === "shell" ? (
        <ShellApp />
      ) : viewMode === "sidebar" ? (
        <NavigationSidebar />
      ) : viewMode === "workspace" ? (
        // WPF owns tab chrome; React only paints Files/Skills/Changes body.
        <WorkspacePane contentOnly />
      ) : (
        <App />
      )}
    </StrictMode>
  );
}
