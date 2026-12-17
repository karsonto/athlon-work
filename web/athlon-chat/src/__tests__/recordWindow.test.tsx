import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import {
  openRecordWindow,
  RecordWindowEngine,
} from "../features/record/RecordWindowEngine";
import { recordWindowStore } from "../features/record/recordWindowStore";
import { NavigationSidebar } from "../features/shell/NavigationSidebar";
import { sidebarStore } from "../features/shell/sidebarStore";

describe("Record Window engine", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    recordWindowStore.resetForTests();
    sidebarStore.applyPatch(1, { enabled: true });
    delete document.documentElement.dataset.capturePrivacy;
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("opens the WPF toolbar via shell.openRecordWindow from the sidebar … menu", async () => {
    const invoke = vi.spyOn(ipcClient, "invoke").mockResolvedValue({ ok: true });

    render(
      <>
        <NavigationSidebar />
        <RecordWindowEngine />
      </>
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Record Window" }));

    await waitFor(() => {
      expect(invoke).toHaveBeenCalledWith("shell.openRecordWindow");
    });
  });

  it("openRecordWindow invokes shell.openRecordWindow", async () => {
    const invoke = vi.spyOn(ipcClient, "invoke").mockResolvedValue({ ok: true });
    openRecordWindow();
    await waitFor(() => {
      expect(invoke).toHaveBeenCalledWith("shell.openRecordWindow");
    });
  });

  it("starts recording on record.command and can pause", async () => {
    class FakeStream {}
    class FakeRecorder {
      state: "inactive" | "recording" | "paused" = "inactive";
      mimeType = "video/webm";
      ondataavailable: ((ev: { data: Blob }) => void) | null = null;
      private listeners = new Map<string, Set<() => void>>();

      start() {
        this.state = "recording";
      }
      stop() {
        this.state = "inactive";
        this.listeners.get("stop")?.forEach((fn) => fn());
      }
      pause() {
        this.state = "paused";
      }
      resume() {
        this.state = "recording";
      }
      addEventListener(type: string, fn: () => void) {
        const set = this.listeners.get(type) ?? new Set();
        set.add(fn);
        this.listeners.set(type, set);
      }
    }

    const recorder = new FakeRecorder();
    vi.stubGlobal("MediaStream", FakeStream);
    vi.stubGlobal(
      "MediaRecorder",
      Object.assign(
        function MediaRecorder() {
          return recorder;
        },
        { isTypeSupported: () => true }
      )
    );

    const tinyPng =
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    vi.spyOn(ipcClient, "invoke").mockImplementation(async (method) => {
      if (method === "shell.captureWindow") {
        return { pngBase64: tinyPng, width: 1, height: 1 };
      }
      return { ok: true };
    });

    HTMLCanvasElement.prototype.getContext = vi.fn(() => ({
      drawImage: vi.fn(),
    })) as unknown as typeof HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.captureStream = vi.fn(
      () => new FakeStream()
    ) as unknown as typeof HTMLCanvasElement.prototype.captureStream;

    vi.stubGlobal(
      "Image",
      class {
        naturalWidth = 10;
        naturalHeight = 10;
        decoding = "async";
        onload: (() => void) | null = null;
        onerror: (() => void) | null = null;
        set src(_v: string) {
          queueMicrotask(() => this.onload?.());
        }
      }
    );

    render(<RecordWindowEngine />);

    act(() => {
      ipcClient.handleHostEvent({
        command: "hostEvent",
        event: "record.command",
        payload: { action: "start", privacy: true },
      });
    });

    await waitFor(() => {
      expect(recordWindowStore.getSnapshot().phase).toBe("recording");
    });
    expect(document.documentElement.dataset.capturePrivacy).toBe("1");

    act(() => {
      ipcClient.handleHostEvent({
        command: "hostEvent",
        event: "record.command",
        payload: { action: "pause" },
      });
    });

    expect(recordWindowStore.getSnapshot().phase).toBe("paused");
    expect(recorder.state).toBe("paused");
  });
});
