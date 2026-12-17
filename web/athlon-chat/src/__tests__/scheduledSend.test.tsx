import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import { composerStore } from "../features/composer/composerStore";
import { scheduledSendStore } from "../features/composer/scheduledSendStore";
import { ComposerDock } from "../features/composer/ComposerDock";
import { DEFAULT_COMPOSER_STATE, type ComposerStateSnapshot } from "../features/composer/composerStore";

function makeState(overrides: Partial<ComposerStateSnapshot> = {}): ComposerStateSnapshot {
  return {
    ...DEFAULT_COMPOSER_STATE,
    enabled: true,
    hasChatMessages: true,
    placeholder: "Ask anything...",
    selectedMode: "Agent",
    isSpeechAvailable: true,
    composerText: "Continue.",
    composerTextVersion: 1,
    ...overrides,
  };
}

describe("Schedule a send", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-12-14T14:35:00"));
    ipcClient.resetForTests();
    composerStore.resetForTests();
    scheduledSendStore.resetForTests();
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

  it("opens Schedule a send from composer … menu and arms a pending banner", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState());
    render(<ComposerDock state={composerStore.getSnapshot()} />);

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.getByRole("menuitem", { name: "Knowledge" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Agent Teams" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: /Schedule a send/i })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("menuitem", { name: "Knowledge" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.navigate",
        params: { target: "Knowledge" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Agent Teams" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.navigate",
        params: { target: "Teams" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: /Schedule a send/i }));

    expect(screen.getByRole("dialog", { name: "Schedule a send" })).toBeInTheDocument();
    expect(screen.getByDisplayValue("Continue.")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "1 hour" }));
    fireEvent.click(screen.getByRole("button", { name: /Send at/i }));

    expect(screen.queryByRole("dialog", { name: "Schedule a send" })).toBeNull();
    expect(screen.getByRole("status")).toHaveTextContent(/Sends 'Continue\.' at/);
    expect(screen.getByRole("button", { name: "Send now" })).toBeInTheDocument();

    // Draft cleared after scheduling.
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.setText", params: { text: "" } })
    );
  });

  it("Send now dispatches composer.send immediately", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "" }));
    scheduledSendStore.openModal("Ping later");
    scheduledSendStore.applyPreset(60);
    expect(scheduledSendStore.confirm()).toBe(true);

    render(<ComposerDock state={composerStore.getSnapshot()} />);
    fireEvent.click(screen.getByRole("button", { name: "Send now" }));

    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.send",
        params: { text: "Ping later" },
      })
    );
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("fires composer.send when the timer elapses", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    scheduledSendStore.openModal("Auto send");
    scheduledSendStore.applyPreset(30);
    expect(scheduledSendStore.confirm()).toBe(true);

    act(() => {
      vi.advanceTimersByTime(30 * 60 * 1000 + 50);
    });

    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.send",
        params: { text: "Auto send" },
      })
    );
    expect(scheduledSendStore.getSnapshot().pending).toBeNull();
  });

  it("cancel clears the pending banner without sending", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "" }));
    scheduledSendStore.openModal("Nope");
    scheduledSendStore.applyPreset(60);
    scheduledSendStore.confirm();

    render(<ComposerDock state={composerStore.getSnapshot()} />);
    fireEvent.click(screen.getByRole("button", { name: "Cancel scheduled send" }));

    expect(screen.queryByRole("status")).toBeNull();
    expect(postMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send" })
    );
  });

  it("repeat mode arms banner and fires on each interval then keeps pending", () => {
    // Monday 2026-12-14 10:00 — inside default Mon–Fri 09:00–18:00
    vi.setSystemTime(new Date(2026, 11, 14, 10, 0, 0, 0));
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "" }));

    scheduledSendStore.openModal("Standup ping");
    scheduledSendStore.setMode("repeat");
    scheduledSendStore.setIntervalMinutes(30);
    expect(scheduledSendStore.confirm()).toBe(true);

    const pending = scheduledSendStore.getSnapshot().pending;
    expect(pending?.kind).toBe("repeat");
    expect(pending?.sendAtMs).toBe(new Date(2026, 11, 14, 10, 30, 0, 0).getTime());

    render(<ComposerDock state={composerStore.getSnapshot()} />);
    expect(screen.getByRole("status")).toHaveTextContent(/Repeats 'Standup ping'/);
    expect(screen.getByRole("status")).toHaveTextContent(/Mon–Fri/);

    act(() => {
      vi.advanceTimersByTime(30 * 60 * 1000 + 50);
    });

    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.send",
        params: { text: "Standup ping" },
      })
    );
    expect(scheduledSendStore.getSnapshot().pending?.kind).toBe("repeat");
    expect(scheduledSendStore.getSnapshot().pending?.sendAtMs).toBe(
      new Date(2026, 11, 14, 11, 0, 0, 0).getTime()
    );

    postMock.mockClear();
    act(() => {
      vi.advanceTimersByTime(30 * 60 * 1000 + 50);
    });
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "composer.send",
        params: { text: "Standup ping" },
      })
    );
  });

  it("cancel stops further repeat sends", () => {
    vi.setSystemTime(new Date(2026, 11, 14, 10, 0, 0, 0));
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    composerStore.applyPatch(1, makeState({ composerText: "" }));

    scheduledSendStore.openModal("Stop me");
    scheduledSendStore.setMode("repeat");
    scheduledSendStore.setIntervalMinutes(30);
    scheduledSendStore.confirm();

    render(<ComposerDock state={composerStore.getSnapshot()} />);
    fireEvent.click(screen.getByRole("button", { name: "Cancel scheduled send" }));

    act(() => {
      vi.advanceTimersByTime(60 * 60 * 1000);
    });

    expect(postMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ method: "composer.send" })
    );
    expect(scheduledSendStore.getSnapshot().pending).toBeNull();
  });
});
