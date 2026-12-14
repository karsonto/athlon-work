import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useSyncExternalStore } from "react";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import {
  composerStore,
  DEFAULT_COMPOSER_STATE,
  type ComposerStateSnapshot,
} from "../state/composerStore";
import { ComposerDock } from "../components/composer/ComposerDock";

function ComposerDockFromStore() {
  const state = useSyncExternalStore(
    composerStore.subscribe,
    composerStore.getSnapshot,
    composerStore.getSnapshot
  );
  return <ComposerDock state={state} />;
}

function makeState(overrides: Partial<ComposerStateSnapshot> = {}): ComposerStateSnapshot {
  return {
    ...DEFAULT_COMPOSER_STATE,
    enabled: true,
    hasChatMessages: true,
    placeholder: "Ask anything...",
    selectedMode: "Agent",
    isSpeechAvailable: true,
    ...overrides,
  };
}

describe("WebBridgeIpcClient", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    vi.useFakeTimers();
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("resolves and rejects RPC calls via rpcResponse", async () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    const p1 = ipcClient.invoke<{ sent: boolean }>("composer.send", { text: "hi" });
    const req1 = postMock.mock.calls[0][0] as { id: string; method: string };
    expect(req1.method).toBe("composer.send");

    ipcClient.handleRpcResponse({
      command: "rpcResponse",
      id: req1.id,
      ok: true,
      result: { sent: true },
    });
    await expect(p1).resolves.toEqual({ sent: true });

    const p2 = ipcClient.invoke("composer.fail");
    const req2 = postMock.mock.calls[1][0] as { id: string };
    ipcClient.handleRpcResponse({
      command: "rpcResponse",
      id: req2.id,
      ok: false,
      error: "boom",
    });
    await expect(p2).rejects.toThrow("boom");
  });

  it("rejects when RPC times out", async () => {
    const p = ipcClient.invoke("composer.slow", undefined, 100);
    vi.advanceTimersByTime(150);
    await expect(p).rejects.toThrow(/IPC timeout/);
  });
});

describe("ComposerDock", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    composerStore.resetForTests();
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("renders centered hero in empty state and docked composer when messages exist", () => {
    const { rerender } = render(
      <ComposerDock
        state={makeState({
          hasChatMessages: false,
          currentSessionTitle: "",
          welcomeTitle: "Welcome to Athlon",
          welcomeDescription: "Start a conversation",
        })}
      />
    );

    expect(screen.getByText("Welcome to Athlon")).toBeInTheDocument();
    expect(screen.getByText("Start a conversation")).toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-empty")).toBeTruthy();

    rerender(<ComposerDock state={makeState({ hasChatMessages: true })} />);
    expect(screen.queryByText("Welcome to Athlon")).not.toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-docked")).toBeTruthy();
  });

  it("keeps composer docked after clear-context when the session still has a title", () => {
    render(
      <ComposerDock
        state={makeState({
          hasChatMessages: false,
          currentSessionTitle: "Prior thread",
          welcomeTitle: "Welcome to Athlon",
          welcomeDescription: "Start a conversation",
        })}
      />
    );

    expect(screen.queryByText("Welcome to Athlon")).not.toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-docked")).toBeTruthy();
  });

  it("opens native WPF menus for Run On / Tool Access", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(
      <ComposerDock
        state={makeState({
          runOnDisplayName: "This PC",
          toolAccessDisplayName: "Ask before running",
        })}
      />
    );

    fireEvent.click(screen.getByText("This PC"));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.openRunOnMenu" })
    );

    fireEvent.click(screen.getByText("Ask before running"));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.openToolAccessMenu" })
    );
  });

  it("renders recoverable error banner with dismiss action", async () => {
    const { ErrorBanner } = await import("../components/ErrorBanner");
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, {
      errorBanner: {
        visible: true,
        message: "Connection failed",
        canResume: true,
        isResuming: false,
        dismissLabel: "Dismiss",
        resumeLabel: "Resume",
        resumingLabel: "Resuming…",
      },
    });

    render(<ErrorBanner />);
    expect(screen.getByText("Connection failed")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Dismiss" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "shell.errorDismiss" })
    );
  });

  it("renders task panel above composer with clear action", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(
      <ComposerDock
        state={makeState({
          showTaskPanel: true,
          tasks: [{ id: "t1", title: "Ship design parity", status: "in_progress" }],
        })}
      />
    );

    expect(screen.getByText("Tasks")).toBeInTheDocument();
    expect(screen.getByText("Ship design parity")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Clear task plan" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.deleteTaskPlan" })
    );
  });

  it("clears composer text immediately on send", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "hello", composerTextVersion: 1 }));
    render(<ComposerDockFromStore />);

    const textarea = screen.getByPlaceholderText("Ask anything...") as HTMLTextAreaElement;
    expect(textarea.value).toBe("hello");
    fireEvent.keyDown(textarea, { key: "Enter" });

    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send", params: { text: "hello" } })
    );
    expect(composerStore.getSnapshot().composerText).toBe("");
    expect(textarea.value).toBe("");
  });

  it("does not restore local text from same-version host patches", () => {
    composerStore.applyPatch(1, {
      composerText: "",
      composerTextVersion: 2,
    });
    composerStore.setLocalText("");
    // Stale host echo of the sent draft at the same text version must not win.
    composerStore.applyPatch(2, {
      composerText: "hello",
      composerTextVersion: 2,
      statusText: "streaming",
    });
    expect(composerStore.getSnapshot().composerText).toBe("");
    expect(composerStore.getSnapshot().statusText).toBe("streaming");
  });

  it("protects Chinese IME composition from accidental Enter submit", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(<ComposerDock state={makeState({ composerText: "你好" })} />);
    const textarea = screen.getByPlaceholderText("Ask anything...");

    fireEvent.compositionStart(textarea);
    fireEvent.keyDown(textarea, { key: "Enter" });
    expect(postMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send" })
    );

    fireEvent.compositionEnd(textarea);
    fireEvent.keyDown(textarea, { key: "Enter" });
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.send" })
    );
  });

  it("supports short-press send and 400ms long-press speech capture", () => {
    vi.useFakeTimers();
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;

    render(<ComposerDock state={makeState({ composerText: "hello", isSpeechAvailable: true })} />);
    const sendBtn = screen.getByRole("button", { name: "Send" });

    // Short press sends immediately
    fireEvent.pointerDown(sendBtn, { button: 0 });
    fireEvent.pointerUp(sendBtn);
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send", params: { text: "hello" } })
    );

    postMock.mockClear();

    // Long press (>=400ms) starts speech and release stops speech without sending
    fireEvent.pointerDown(sendBtn, { button: 0 });
    act(() => {
      vi.advanceTimersByTime(420);
    });
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.speechStart" })
    );

    fireEvent.pointerUp(sendBtn);
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.speechStop" })
    );
    expect(postMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send" })
    );

    vi.useRealTimers();
  });

  it("renders action bars, knowledge chips, and invokes mode/action RPCs", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(
      <ComposerDock
        state={makeState({
          selectedMode: "Plan",
          planBar: { visible: true, title: "Plan ready", canBuild: true, canRevise: true },
          knowledgeCollections: [{ id: "k1", name: "Docs", selected: true }],
          queuedTurns: [{ queueId: "q1", text: "next prompt", imageCount: 0, images: [] }],
        })}
      />
    );

    expect(screen.getByText("Plan ready")).toBeInTheDocument();
    expect(screen.getByText("Docs")).toBeInTheDocument();
    expect(screen.getByText("next prompt")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Build" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.planAction", params: { action: "build" } })
    );

    fireEvent.click(screen.getByRole("button", { name: /Plan/i }));
    fireEvent.click(screen.getByRole("button", { name: "Agent" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.selectMode", params: { mode: "Agent" } })
    );
  });
});
