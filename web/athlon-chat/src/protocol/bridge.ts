import { AguiEvent, HostWebMessageCommand, decodeBase64Utf8 } from "./types";
import { timelineStore } from "../state/timelineStore";

declare global {
  interface Window {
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
  }
  const syntaxStyle = document.getElementById("chat-code-syntax");
  if (syntaxStyle && syntaxB64) {
    syntaxStyle.textContent = decodeBase64Utf8(syntaxB64);
  }
  timelineStore.bumpTheme();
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
    timelineStore.handleCommand(command, postToHost);
  };
  window.handleEvent = (event: AguiEvent) => {
    timelineStore.handleEvent(event);
  };

  if (window.chrome?.webview?.addEventListener) {
    window.chrome.webview.addEventListener("message", (event) => {
      try {
        const data = typeof event.data === "string" ? JSON.parse(event.data) : event.data;
        if (data && typeof data === "object") {
          timelineStore.handleCommand(data as HostWebMessageCommand, postToHost);
        }
      } catch (err) {
        console.warn("chat web message failed", err);
      }
    });
  }
}
