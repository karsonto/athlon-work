import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import { CaptureWindowModal, openCaptureWindow } from "../features/capture/CaptureWindowModal";
import { captureWindowStore } from "../features/capture/captureWindowStore";

describe("Capture Window", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    captureWindowStore.resetForTests();
    delete document.documentElement.dataset.capturePrivacy;
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("captures via shell.captureWindow then opens the modal", async () => {
    render(<CaptureWindowModal />);
    expect(screen.queryByRole("dialog", { name: "Capture Window" })).toBeNull();

    const invoke = vi.spyOn(ipcClient, "invoke").mockImplementation(async (method) => {
      if (method === "shell.captureWindow") {
        return { pngBase64: "aGVsbG8=", width: 120, height: 80, mimeType: "image/png" };
      }
      return {};
    });

    await act(async () => {
      await openCaptureWindow();
    });

    expect(invoke).toHaveBeenCalledWith("shell.captureWindow");
    expect(screen.getByRole("dialog", { name: "Capture Window" })).toBeInTheDocument();
    expect(screen.getByAltText("Window capture")).toBeInTheDocument();
    expect(document.documentElement.dataset.capturePrivacy).toBeUndefined();
  });

  it("applies privacy redaction while capturing", async () => {
    captureWindowStore.setPrivacy(true);
    let sawPrivacy = false;

    vi.spyOn(ipcClient, "invoke").mockImplementation(async (method) => {
      if (method === "shell.captureWindow") {
        sawPrivacy = document.documentElement.dataset.capturePrivacy === "1";
        return { pngBase64: "abc", width: 10, height: 10 };
      }
      return {};
    });

    await act(async () => {
      await openCaptureWindow();
    });

    expect(sawPrivacy).toBe(true);
    expect(document.documentElement.dataset.capturePrivacy).toBeUndefined();
  });

  it("copies a capture through the host bridge", async () => {
    const invoke = vi.spyOn(ipcClient, "invoke").mockResolvedValue({ ok: true });
    captureWindowStore.setCapture("dGVzdA==", 40, 30);
    render(<CaptureWindowModal />);

    fireEvent.click(screen.getByRole("button", { name: /^Copy$/i }));

    await waitFor(() => {
      expect(invoke).toHaveBeenCalledWith(
        "shell.copyCapturePng",
        expect.objectContaining({ pngBase64: expect.any(String) })
      );
    });
  });
});
