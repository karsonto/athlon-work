import { AguiEvent, HostWebMessageCommand, decodeBase64Utf8 } from "./types";
import { timelineStore } from "../features/timeline/timelineStore";
import {
  ipcClient,
  type HostEventMessage,
  type RpcResponseMessage,
  type StatePatchMessage,
} from "./ipc";
import { composerStore, type ComposerStateSnapshot } from "../features/composer/composerStore";
import { sidebarStore, type SidebarStateSnapshot } from "../features/shell/sidebarStore";
import { workspaceStore, type WorkspaceStateSnapshot } from "../features/workspace/workspaceStore";
import { layoutStore, type LayoutStateSnapshot } from "../features/shell/layoutStore";
import { editorStore, type EditorStateSnapshot } from "../features/editor/editorStore";
import { skillHubStore, type SkillHubStateSnapshot } from "../features/skillhub/skillHubStore";
import { settingsStore, type SettingsStateSnapshot } from "../features/settings/settingsStore";
import { knowledgeStore, type KnowledgeStateSnapshot } from "../features/knowledge/knowledgeStore";
import { teamsStore, type TeamsStateSnapshot } from "../features/teams/teamsStore";

declare global {
  interface Window {
    __chatView?: string;
    chrome?: {
      webview?: {
        postMessage: (payload: Record<string, unknown>) => void;
        addEventListener: (
          type: string,
          listener: (event: { data: unknown }) => void
        ) => void;
      };
    };
    __chatI18n?: Record<string, string>;
    __chatAssets?: {
      mermaidBase?: string;
      mermaid?: string;
      cache?: string;
      theme?: string;
      atomicReplay?: string;
    };
    __chatTts?: { enabled?: boolean };
    mermaid?: {
      initialize: (cfg: Record<string, unknown>) => void;
      render: (id: string, source: string) => Promise<{ svg: string }> | { svg: string };
    };
    applyThemeUpdate?: (highlightHref: string, tokensB64: string, syntaxB64: string) => void;
    refreshMermaidTheme?: () => void;
    applyChatI18n?: () => void;
    applyChatTtsConfig?: () => void;
    scrollToBottom?: (force?: boolean) => void;
    handleWebMessage?: (command: HostWebMessageCommand) => void;
    handleEvent?: (event: AguiEvent) => void;
  }
}

export function postToHost(payload: Record<string, unknown>): void {
  try {
    if (window.chrome?.webview?.postMessage) {
      window.chrome.webview.postMessage(payload);
    }
  } catch (err) {
    console.warn("postToHost failed", err);
  }
}

function applyThemeUpdate(highlightHref: string, tokensB64: string, syntaxB64: string) {
  const link = document.querySelector<HTMLLinkElement>('link[href*="github"]');
  if (link && highlightHref) {
    link.href = highlightHref;
  }
  const tokensStyle = document.getElementById("chat-theme-tokens");
  if (tokensStyle && tokensB64) {
    tokensStyle.textContent = decodeBase64Utf8(tokensB64);
    const scheme = getComputedStyle(document.documentElement)
      .getPropertyValue("--color-scheme")
      .trim();
    if (scheme === "light" || scheme === "dark") {
      document.documentElement.dataset.theme = scheme;
      document.documentElement.style.colorScheme = scheme;
    }
  }
  const syntaxStyle = document.getElementById("chat-code-syntax");
  if (syntaxStyle && syntaxB64) {
    syntaxStyle.textContent = decodeBase64Utf8(syntaxB64);
  }
  timelineStore.bumpTheme();
}

function dispatchHostMessage(data: Record<string, unknown>) {
  const command = data.command;
  if (command === "rpcResponse") {
    ipcClient.handleRpcResponse(data as unknown as RpcResponseMessage);
    return;
  }
  if (command === "statePatch") {
    const patch = data as unknown as StatePatchMessage;
    if (patch.topic === "composer" && patch.state && typeof patch.state === "object") {
      composerStore.applyPatch(patch.version || 0, patch.state as Partial<ComposerStateSnapshot>);
    } else if (patch.topic === "sidebar" && patch.state && typeof patch.state === "object") {
      sidebarStore.applyPatch(patch.version || 0, patch.state as Partial<SidebarStateSnapshot>);
    } else if (patch.topic === "workspace" && patch.state && typeof patch.state === "object") {
      workspaceStore.applyPatch(patch.version || 0, patch.state as Partial<WorkspaceStateSnapshot>);
    } else if (patch.topic === "layout" && patch.state && typeof patch.state === "object") {
      layoutStore.applyPatch(patch.version || 0, patch.state as Partial<LayoutStateSnapshot>);
    } else if (patch.topic === "editor" && patch.state && typeof patch.state === "object") {
      editorStore.applyPatch(patch.version || 0, patch.state as Partial<EditorStateSnapshot>);
    } else if (patch.topic === "skillhub" && patch.state && typeof patch.state === "object") {
      skillHubStore.applyPatch(patch.version || 0, patch.state as Partial<SkillHubStateSnapshot>);
    } else if (patch.topic === "settings" && patch.state && typeof patch.state === "object") {
      settingsStore.applyPatch(patch.version || 0, patch.state as Partial<SettingsStateSnapshot>);
    } else if (patch.topic === "knowledge" && patch.state && typeof patch.state === "object") {
      knowledgeStore.applyPatch(patch.version || 0, patch.state as Partial<KnowledgeStateSnapshot>);
    } else if (patch.topic === "teams" && patch.state && typeof patch.state === "object") {
      teamsStore.applyPatch(patch.version || 0, patch.state as Partial<TeamsStateSnapshot>);
    }
    return;
  }
  if (command === "hostEvent") {
    ipcClient.handleHostEvent(data as unknown as HostEventMessage);
    return;
  }
  timelineStore.handleCommand(data as unknown as HostWebMessageCommand, postToHost);
}

let bridgeInstalled = false;

export function installHostBridge() {
  if (bridgeInstalled || typeof window === "undefined") return;
  bridgeInstalled = true;

  window.applyThemeUpdate = applyThemeUpdate;
  window.refreshMermaidTheme = () => timelineStore.bumpTheme();
  window.applyChatI18n = () => timelineStore.bumpI18n();
  window.applyChatTtsConfig = () => {
    timelineStore.syncTtsConfig(Boolean(window.__chatTts?.enabled));
  };
  window.scrollToBottom = (force?: boolean) => {
    timelineStore.requestScrollToBottom(Boolean(force));
  };
  window.handleWebMessage = (command: HostWebMessageCommand) => {
    dispatchHostMessage(command as unknown as Record<string, unknown>);
  };
  window.handleEvent = (event: AguiEvent) => {
    timelineStore.handleEvent(event);
  };

  if (window.chrome?.webview?.addEventListener) {
    window.chrome.webview.addEventListener("message", (event) => {
      try {
        const data = typeof event.data === "string" ? JSON.parse(event.data) : event.data;
        if (data && typeof data === "object") {
          dispatchHostMessage(data as Record<string, unknown>);
        }
      } catch (err) {
        console.warn("chat web message failed", err);
      }
    });
  }
}
