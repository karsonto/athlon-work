import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import {
  openRecordWindow,
  RecordWindowToolbar,
} from "../components/record/RecordWindowToolbar";
import { recordWindowStore } from "../state/recordWindowStore";
import { NavigationSidebar } from "../components/sidebar/NavigationSidebar";
import { sidebarStore } from "../state/sidebarStore";

describe("Record Window toolbar", () => {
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

  it("opens a floating toolbar from the sidebar … menu", () => {
    render(
      <>
        <NavigationSidebar />
        <RecordWindowToolbar />
      </>
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Record Window" }));

    expect(screen.getByRole("dialog", { name: "Record Window" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Close" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Start/i })).toBeInTheDocument();
  });

  it("openRecordWindow shows Start / Save / Close controls", async () => {
    render(<RecordWindowToolbar />);
    act(() => {
      openRecordWindow();
    });

    expect(screen.getByRole("dialog", { name: "Record Window" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Start/i })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Save/i })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    await waitFor(() => {
      expect(screen.queryByRole("dialog", { name: "Record Window" })).toBeNull();
    });
  });

  it("starts recording via shell.captureWindow frames and can pause", async () => {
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

    render(<RecordWindowToolbar />);
    act(() => openRecordWindow());

    fireEvent.click(screen.getByRole("button", { name: /Start/i }));

    await waitFor(() => {
      expect(screen.getByRole("button", { name: /Pause/i })).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole("button", { name: /Pause/i }));
    expect(screen.getByRole("button", { name: /Resume/i })).toBeInTheDocument();
    expect(recorder.state).toBe("paused");
  });
});
