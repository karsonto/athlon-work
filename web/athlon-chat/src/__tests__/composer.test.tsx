import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useSyncExternalStore } from "react";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import {
  composerStore,
  DEFAULT_COMPOSER_STATE,
  type ComposerStateSnapshot,
} from "../features/composer/composerStore";
import { ComposerDock } from "../features/composer/ComposerDock";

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
          welcomeTitle: "Welcome to Lingshu",
          welcomeDescription: "Start a conversation",
        })}
      />
    );

    expect(screen.getByText("Welcome to Lingshu")).toBeInTheDocument();
    expect(screen.getByText("Start a conversation")).toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-empty")).toBeTruthy();

    rerender(<ComposerDock state={makeState({ hasChatMessages: true })} />);
    expect(screen.queryByText("Welcome to Lingshu")).not.toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-docked")).toBeTruthy();
  });

  it("centers the empty hero for a New Chat placeholder title", () => {
    render(
      <ComposerDock
        state={makeState({
          hasChatMessages: false,
          currentSessionTitle: "New Chat",
          welcomeTitle: "Welcome to Lingshu",
          welcomeDescription: "Start a conversation",
        })}
      />
    );

    expect(screen.getByText("Welcome to Lingshu")).toBeInTheDocument();
    expect(document.querySelector(".composer-dock.is-empty")).toBeTruthy();
  });

  it("always shows reasoning picker and sets effort", async () => {
    const invoke = vi.spyOn(ipcClient, "invoke").mockResolvedValue({ ok: true });
    try {
      render(
        <ComposerDock
          state={makeState({
            reasoningEffort: "high",
            modelName: "gpt-4.1-mini",
          })}
        />
      );

      const send = screen.getByRole("button", { name: /^Send$/i });
      const reasoningBtn = screen.getByRole("button", { name: /Reasoning: High/i });
      expect(
        reasoningBtn.compareDocumentPosition(send) & Node.DOCUMENT_POSITION_FOLLOWING
      ).toBeTruthy();

      fireEvent.click(reasoningBtn);
      const dialog = screen.getByRole("dialog", { name: "Reasoning" });
      expect(dialog).toBeInTheDocument();
      expect(within(dialog).getByRole("slider", { name: /Reasoning effort/i })).toBeInTheDocument();
      fireEvent.click(within(dialog).getByRole("button", { name: /Max/i }));
      expect(invoke).toHaveBeenCalledWith("composer.setReasoningEffort", { effort: "max" });

      fireEvent.mouseDown(document.body);
      expect(screen.queryByRole("dialog", { name: "Reasoning" })).not.toBeInTheDocument();
    } finally {
      invoke.mockRestore();
    }
  });

  it("keeps composer docked after clear-context when the session still has a title", () => {
    render(
      <ComposerDock
        state={makeState({
          hasChatMessages: false,
          currentSessionTitle: "Prior thread",
          welcomeTitle: "Welcome to Lingshu",
          welcomeDescription: "Start a conversation",
        })}
      />
    );

    expect(screen.queryByText("Welcome to Lingshu")).not.toBeInTheDocument();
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
    const { ErrorBanner } = await import("../features/composer/ErrorBanner");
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
    // Folded by default: the plan list stays hidden until the header is clicked.
    expect(document.querySelector(".composer-task-list")).toBeNull();
    expect(screen.queryByText("Ship design parity")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Expand tasks" }));
    expect(screen.getByText("Ship design parity")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Clear task plan" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.deleteTaskPlan" })
    );
  });

  it("collapses and expands the task panel", () => {
    render(
      <ComposerDock
        state={makeState({
          showTaskPanel: true,
          tasks: [
            { id: "t1", title: "Ship design parity", status: "completed" },
            { id: "t2", title: "Wire collapse", status: "in_progress" },
          ],
        })}
      />
    );

    expect(document.querySelector(".composer-task-list")).toBeNull();
    expect(screen.getByText(/1\/2 · Wire collapse/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Expand tasks" }));
    expect(document.querySelector(".composer-task-list")).toBeTruthy();
    expect(screen.getByText("Wire collapse")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Collapse tasks" }));
    expect(document.querySelector(".composer-task-list")).toBeNull();
  });

  it("clears composer text immediately on send", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "hello", composerTextVersion: 1 }));
    render(<ComposerDockFromStore />);

    const editor = screen.getByRole("textbox");
    expect(editor).toHaveAttribute("data-value", "hello");
    fireEvent.keyDown(editor, { key: "Enter" });

    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send", params: { text: "hello" } })
    );
    expect(composerStore.getSnapshot().composerText).toBe("");
    expect(editor).toHaveAttribute("data-value", "");
  });

  it("keeps composer empty when host re-pushes the sent draft after clear", () => {
    composerStore.applyPatch(1, makeState({ composerText: "hello", composerTextVersion: 1 }));
    composerStore.clearAfterSend();
    expect(composerStore.getSnapshot().composerText).toBe("");

    // Mid-send / delayed host snapshot still carrying the draft must not resurrect it.
    composerStore.applyPatch(2, {
      composerText: "hello",
      composerTextVersion: 3,
      statusText: "streaming",
    });
    expect(composerStore.getSnapshot().composerText).toBe("");
    expect(composerStore.getSnapshot().statusText).toBe("streaming");

    // Authoritative empty ack releases the guard.
    composerStore.applyPatch(3, {
      composerText: "",
      composerTextVersion: 4,
    });
    expect(composerStore.getSnapshot().composerText).toBe("");

    // Later host drafts (user typing elsewhere / restore) can apply again.
    composerStore.applyPatch(4, {
      composerText: "next",
      composerTextVersion: 5,
    });
    expect(composerStore.getSnapshot().composerText).toBe("next");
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
    const editor = screen.getByRole("textbox");

    fireEvent.compositionStart(editor);
    fireEvent.keyDown(editor, { key: "Enter" });
    expect(postMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send" })
    );

    fireEvent.compositionEnd(editor);
    fireEvent.keyDown(editor, { key: "Enter" });
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ type: "rpcRequest", method: "composer.send" })
    );
  });

  it("renders skill/file mention chips from token text", () => {
    composerStore.applyPatch(
      1,
      makeState({
        composerText: "run //skill:clone on @src/App.tsx ",
        composerTextVersion: 1,
      })
    );
    render(<ComposerDockFromStore />);

    const editor = screen.getByRole("textbox");
    expect(editor.querySelectorAll(".composer-mention-chip")).toHaveLength(2);
    expect(editor.querySelector(".kind-skill")?.textContent).toContain("/skills:clone");
    expect(editor.querySelector(".kind-file")?.textContent).toContain("App.tsx");
    expect(editor).toHaveAttribute("data-value", "run //skill:clone on @src/App.tsx ");
  });

  it("shows grouped Skills popup and inserts a skill chip on accept", async () => {
    vi.useFakeTimers();
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    const { ComposerEditor } = await import("../features/composer/ComposerEditor");
    let value = "/";
    const onChange = vi.fn((next: string) => {
      value = next;
    });

    const view = render(
      <ComposerEditor
        value={value}
        valueVersion={1}
        placeholder="Ask anything..."
        isEmptyLayout={false}
        onChange={onChange}
        onSubmit={() => {}}
        onFilesDrop={() => {}}
      />
    );

    const editor = screen.getByRole("textbox");
    editor.focus();
    editor.textContent = "/";
    const range = document.createRange();
    range.selectNodeContents(editor);
    range.collapse(false);
    const sel = window.getSelection();
    sel?.removeAllRanges();
    sel?.addRange(range);
    fireEvent.input(editor);
    act(() => {
      vi.advanceTimersByTime(80);
    });

    const completeReq = postMock.mock.calls.find(
      (call) => (call[0] as { method?: string }).method === "composer.complete"
    )?.[0] as { id: string; method: string };

    expect(completeReq?.method).toBe("composer.complete");
    ipcClient.handleRpcResponse({
      command: "rpcResponse",
      id: completeReq.id,
      ok: true,
      result: {
        isOpen: true,
        selectedIndex: 0,
        items: [
          {
            kind: "skill",
            displayText: "clone",
            insertText: "//skill:clone",
            detail: "clone",
            badge: "Skill",
          },
        ],
      },
    });

    await act(async () => {
      await Promise.resolve();
    });

    expect(screen.getByRole("listbox", { name: "Skills" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: /\/skills:clone/i })).toBeInTheDocument();

    fireEvent.mouseDown(screen.getByRole("option", { name: /\/skills:clone/i }));
    const acceptReq = postMock.mock.calls.find(
      (call) => (call[0] as { method?: string }).method === "composer.acceptCompletion"
    )?.[0] as { id: string };

    ipcClient.handleRpcResponse({
      command: "rpcResponse",
      id: acceptReq.id,
      ok: true,
      result: {
        accepted: true,
        text: "//skill:clone ",
        caretIndex: "//skill:clone ".length,
      },
    });

    await act(async () => {
      await Promise.resolve();
      await Promise.resolve();
    });

    expect(onChange).toHaveBeenCalledWith("//skill:clone ");
    view.rerender(
      <ComposerEditor
        value={value}
        valueVersion={2}
        placeholder="Ask anything..."
        isEmptyLayout={false}
        onChange={onChange}
        onSubmit={() => {}}
        onFilesDrop={() => {}}
      />
    );

    expect(
      screen.getByRole("textbox").querySelector(".composer-mention-chip.kind-skill")?.textContent
    ).toContain("/skills:clone");

    const acceptedEditor = screen.getByRole("textbox");
    await act(async () => {
      await Promise.resolve();
      vi.advanceTimersByTime(0);
    });
    expect(document.activeElement).toBe(acceptedEditor);

    acceptedEditor.appendChild(document.createTextNode("now type"));
    fireEvent.input(acceptedEditor);
    expect(onChange).toHaveBeenLastCalledWith("//skill:clone now type");
    // Chip must remain; typing after accept must not wipe/rebuild away the selection.
    expect(acceptedEditor.querySelectorAll(".composer-mention-chip")).toHaveLength(1);

    vi.useRealTimers();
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
          planBar: {
            visible: true,
            title: "Describe the revision in the composer, then send",
            isRevising: true,
          },
          knowledgeCollections: [{ id: "k1", name: "Docs", selected: true }],
          queuedTurns: [{ queueId: "q1", text: "next prompt", imageCount: 0, images: [] }],
        })}
      />
    );

    expect(
      screen.getByText("Describe the revision in the composer, then send")
    ).toBeInTheDocument();
    expect(screen.getByText("Docs")).toBeInTheDocument();
    expect(screen.getByText("next prompt")).toBeInTheDocument();

    // Build lives on the timeline plan card; the composer bar only hosts Cancel Revise.
    expect(screen.queryByRole("button", { name: "Build" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Cancel Revise" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.planAction",
        params: { action: "cancelRevise" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: /Plan/i }));
    fireEvent.click(screen.getByRole("button", { name: "Agent" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.selectMode", params: { mode: "Agent" } })
    );
  });

  it("renders ask-user as an animated bubble with selectable options", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(
      <ComposerDock
        state={makeState({
          questionBar: {
            visible: true,
            showFreeText: true,
            questions: [
              {
                id: "q1",
                prompt: "Which approach?",
                options: [
                  { id: "a", label: "Refactor" },
                  { id: "b", label: "Rewrite" },
                ],
              },
            ],
          },
        })}
      />
    );

    expect(screen.getByRole("region", { name: "模型提问" })).toBeInTheDocument();
    expect(screen.getByText("Which approach?")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Refactor/i }));
    expect(screen.getByRole("button", { name: /Refactor/i })).toHaveAttribute(
      "aria-pressed",
      "true"
    );
    fireEvent.click(screen.getByRole("button", { name: "提交" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.questionSubmit",
        params: expect.objectContaining({
          selections: { q1: ["a"] },
        }),
      })
    );
  });
});
