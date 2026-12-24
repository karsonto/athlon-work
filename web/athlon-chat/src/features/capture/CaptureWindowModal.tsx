import { useCallback, useEffect, useMemo, useRef, useSyncExternalStore } from "react";
import {
  Camera,
  Copy,
  Maximize2,
  RefreshCw,
  Save,
  X,
  ZoomIn,
  ZoomOut,
} from "lucide-react";
import { useDraggableDialog } from "../shell/useDraggableDialog";
import { OVERLAY_DISMISS_EVENT } from "../shell/overlayDismiss";
import { ipcClient } from "../../protocol/ipc";
import {
  CAPTURE_BACKGROUNDS,
  captureWindowStore,
  type CaptureBackgroundId,
} from "./captureWindowStore";

interface CaptureResponse {
  pngBase64: string;
  width: number;
  height: number;
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function waitFrames(count = 2): Promise<void> {
  return new Promise((resolve) => {
    let left = count;
    const step = () => {
      left -= 1;
      if (left <= 0) resolve();
      else requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  });
}

async function composeExportPng(options: {
  source: HTMLImageElement;
  backgroundId: CaptureBackgroundId;
  padding: number;
  shadow: boolean;
}): Promise<Blob> {
  const { source, backgroundId, padding, shadow } = options;
  const bg = CAPTURE_BACKGROUNDS.find((item) => item.id === backgroundId);
  const pad = Math.max(0, padding);
  const width = source.naturalWidth + pad * 2;
  const height = source.naturalHeight + pad * 2;
  const canvas = document.createElement("canvas");
  canvas.width = width;
  canvas.height = height;
  const ctx = canvas.getContext("2d");
  if (!ctx) throw new Error("Canvas unavailable");

  if (backgroundId === "transparent") {
    // Leave transparent.
  } else if (bg?.css.startsWith("linear-gradient") || bg?.css.startsWith("radial-gradient")) {
    // Approximate linear gradients as a filled rect using an offscreen CSS paint via DOM.
    const temp = document.createElement("div");
    temp.style.cssText = `width:${width}px;height:${height}px;background:${bg.css};`;
    document.body.appendChild(temp);
    try {
      // Fallback solid fill if html2canvas isn't available — sample via createLinearGradient parse.
      paintCssBackground(ctx, bg.css, width, height);
    } finally {
      temp.remove();
    }
  } else if (bg) {
    ctx.fillStyle = bg.css;
    ctx.fillRect(0, 0, width, height);
  }

  if (shadow) {
    ctx.save();
    ctx.shadowColor = "rgba(0,0,0,0.45)";
    ctx.shadowBlur = Math.max(24, Math.round(pad * 0.55));
    ctx.shadowOffsetY = Math.max(10, Math.round(pad * 0.18));
    ctx.fillStyle = "#000";
    roundRect(ctx, pad, pad, source.naturalWidth, source.naturalHeight, 14);
    ctx.fill();
    ctx.restore();
  }

  roundRect(ctx, pad, pad, source.naturalWidth, source.naturalHeight, 14);
  ctx.save();
  ctx.clip();
  ctx.drawImage(source, pad, pad);
  ctx.restore();

  // Soft border around the window card.
  ctx.strokeStyle = "rgba(255,255,255,0.08)";
  ctx.lineWidth = 1;
  roundRect(ctx, pad + 0.5, pad + 0.5, source.naturalWidth - 1, source.naturalHeight - 1, 14);
  ctx.stroke();

  return await new Promise<Blob>((resolve, reject) => {
    canvas.toBlob((blob) => {
      if (blob) resolve(blob);
      else reject(new Error("Failed to encode PNG"));
    }, "image/png");
  });
}

function paintCssBackground(
  ctx: CanvasRenderingContext2D,
  css: string,
  width: number,
  height: number
): void {
  const match = css.match(/linear-gradient\(([^,]+),\s*(.+)\)/i);
  if (!match) {
    ctx.fillStyle = css;
    ctx.fillRect(0, 0, width, height);
    return;
  }

  const angleRaw = match[1].trim();
  const stopsRaw = match[2];
  const angleDeg = angleRaw.endsWith("deg") ? parseFloat(angleRaw) : 145;
  const rad = ((angleDeg - 90) * Math.PI) / 180;
  const x = Math.cos(rad);
  const y = Math.sin(rad);
  const half = Math.abs(width * x) + Math.abs(height * y);
  const gradient = ctx.createLinearGradient(
    width / 2 - (x * half) / 2,
    height / 2 - (y * half) / 2,
    width / 2 + (x * half) / 2,
    height / 2 + (y * half) / 2
  );

  const stopParts = stopsRaw.split(/,(?![^(]*\))/).map((part) => part.trim());
  stopParts.forEach((part, index) => {
    const bits = part.split(/\s+/);
    const color = bits[0];
    const pct =
      bits[1] && bits[1].endsWith("%")
        ? parseFloat(bits[1]) / 100
        : index / Math.max(1, stopParts.length - 1);
    try {
      gradient.addColorStop(Math.min(1, Math.max(0, pct)), color);
    } catch {
      // Ignore invalid stop.
    }
  });

  ctx.fillStyle = gradient;
  ctx.fillRect(0, 0, width, height);
}

function roundRect(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  r: number
): void {
  const radius = Math.min(r, w / 2, h / 2);
  ctx.beginPath();
  ctx.moveTo(x + radius, y);
  ctx.arcTo(x + w, y, x + w, y + h, radius);
  ctx.arcTo(x + w, y + h, x, y + h, radius);
  ctx.arcTo(x, y + h, x, y, radius);
  ctx.arcTo(x, y, x + w, y, radius);
  ctx.closePath();
}

async function blobToBase64(blob: Blob): Promise<string> {
  const buffer = await blob.arrayBuffer();
  let binary = "";
  const bytes = new Uint8Array(buffer);
  for (let i = 0; i < bytes.length; i++) binary += String.fromCharCode(bytes[i]!);
  return btoa(binary);
}

export async function runWindowCapture(privacy: boolean): Promise<void> {
  captureWindowStore.setCapturing(true);
  const root = document.documentElement;
  const prev = root.dataset.capturePrivacy;
  try {
    if (privacy) root.dataset.capturePrivacy = "1";
    else delete root.dataset.capturePrivacy;
    await waitFrames(2);
    await sleep(40);
    const res = await ipcClient.invoke<CaptureResponse>("shell.captureWindow");
    if (!res?.pngBase64) {
      throw new Error("Capture returned no image");
    }
    captureWindowStore.setCapture(res.pngBase64, res.width, res.height);
  } catch (error) {
    captureWindowStore.setError(error instanceof Error ? error.message : String(error));
  } finally {
    if (prev) root.dataset.capturePrivacy = prev;
    else delete root.dataset.capturePrivacy;
  }
}

export function CaptureWindowModal() {
  const state = useSyncExternalStore(
    captureWindowStore.subscribe,
    captureWindowStore.getSnapshot,
    captureWindowStore.getSnapshot
  );
  const imgRef = useRef<HTMLImageElement>(null);
  const previewRef = useRef<HTMLDivElement>(null);
  const { dialogStyle, dragHandleProps } = useDraggableDialog(state.open);

  const background = useMemo(
    () => CAPTURE_BACKGROUNDS.find((item) => item.id === state.backgroundId) ?? CAPTURE_BACKGROUNDS[0],
    [state.backgroundId]
  );

  const imageUrl = state.pngBase64 ? `data:image/png;base64,${state.pngBase64}` : null;

  useEffect(() => {
    if (!state.open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") captureWindowStore.close();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [state.open]);

  const retake = useCallback(async () => {
    // Hide modal chrome so it is not in the screenshot.
    const modal = previewRef.current?.closest(".capture-window-modal") as HTMLElement | null;
    if (modal) modal.style.visibility = "hidden";
    try {
      await sleep(30);
      await runWindowCapture(state.privacy);
    } finally {
      if (modal) modal.style.visibility = "";
    }
  }, [state.privacy]);

  const exportBlob = useCallback(async () => {
    const img = imgRef.current;
    if (!img || !state.pngBase64) throw new Error("Nothing to export");
    if (!img.complete || img.naturalWidth === 0) {
      throw new Error("Image not ready");
    }
    return composeExportPng({
      source: img,
      backgroundId: state.backgroundId,
      padding: state.padding,
      shadow: state.shadow,
    });
  }, [state.backgroundId, state.padding, state.pngBase64, state.shadow]);

  const handleCopy = useCallback(async () => {
    try {
      let base64: string;
      try {
        const blob = await exportBlob();
        base64 = await blobToBase64(blob);
      } catch {
        // jsdom / restricted canvases: fall back to the raw window shot.
        if (!state.pngBase64) throw new Error("Nothing to copy");
        base64 = state.pngBase64;
      }
      await ipcClient.invoke("shell.copyCapturePng", { pngBase64: base64 });
    } catch (error) {
      captureWindowStore.setError(error instanceof Error ? error.message : String(error));
    }
  }, [exportBlob, state.pngBase64]);

  const handleSave = useCallback(async () => {
    try {
      let base64: string;
      try {
        const blob = await exportBlob();
        base64 = await blobToBase64(blob);
      } catch {
        if (!state.pngBase64) throw new Error("Nothing to save");
        base64 = state.pngBase64;
      }
      await ipcClient.invoke("shell.saveCapturePng", {
        pngBase64: base64,
        fileName: `athlon-capture-${Date.now()}.png`,
      });
    } catch (error) {
      captureWindowStore.setError(error instanceof Error ? error.message : String(error));
    }
  }, [exportBlob, state.pngBase64]);

  useEffect(() => {
    if (!state.open) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") captureWindowStore.close();
    };
    const onDismiss = () => captureWindowStore.close();
    document.addEventListener("keydown", onKeyDown);
    window.addEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      window.removeEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    };
  }, [state.open]);

  if (!state.open) return null;

  return (
    <div
      className="capture-window-modal"
      role="dialog"
      aria-modal="true"
      aria-label="Capture Window"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) captureWindowStore.close();
      }}
    >
      <div className="capture-window-dialog" style={dialogStyle}>
        <header className="capture-window-header dialog-drag-handle" {...dragHandleProps}>
          <div className="capture-window-title">
            <Camera size={16} />
            <span>Capture Window</span>
          </div>
          <button
            type="button"
            className="capture-window-icon-btn"
            aria-label="Close"
            onClick={() => captureWindowStore.close()}
          >
            <X size={16} />
          </button>
        </header>

        <div className="capture-window-toolbar">
          <button
            type="button"
            className="capture-window-icon-btn"
            aria-label="Zoom out"
            onClick={() => captureWindowStore.setZoom(state.zoom / 1.15)}
          >
            <ZoomOut size={15} />
          </button>
          <span className="capture-window-zoom-label">{Math.round(state.zoom * 100)}%</span>
          <button
            type="button"
            className="capture-window-icon-btn"
            aria-label="Zoom in"
            onClick={() => captureWindowStore.setZoom(state.zoom * 1.15)}
          >
            <ZoomIn size={15} />
          </button>
          <button
            type="button"
            className="capture-window-icon-btn"
            aria-label="Reset zoom"
            onClick={() => captureWindowStore.setZoom(1)}
          >
            <Maximize2 size={15} />
          </button>
        </div>

        <div className="capture-window-body">
          <div
            ref={previewRef}
            className={`capture-window-preview${state.backgroundId === "transparent" ? " is-checker" : ""}`}
          >
            {state.capturing ? (
              <div className="capture-window-status">Capturing…</div>
            ) : imageUrl ? (
              <div
                className="capture-window-stage"
                style={{
                  background: state.backgroundId === "transparent" ? undefined : background.css,
                  padding: state.padding,
                  transform: `scale(${state.zoom})`,
                }}
              >
                <img
                  ref={imgRef}
                  className={`capture-window-shot${state.shadow ? " has-shadow" : ""}`}
                  src={imageUrl}
                  alt="Window capture"
                  draggable={false}
                />
              </div>
            ) : (
              <div className="capture-window-status">
                {state.error ? state.error : "No capture yet"}
              </div>
            )}
          </div>

          <aside className="capture-window-sidebar">
            <div className="capture-window-section-label">Background</div>
            <div className="capture-window-swatches">
              {CAPTURE_BACKGROUNDS.map((item) => (
                <button
                  key={item.id}
                  type="button"
                  title={item.label}
                  aria-label={item.label}
                  aria-pressed={state.backgroundId === item.id}
                  className={`capture-window-swatch${item.id === "transparent" ? " is-checker" : ""}${
                    state.backgroundId === item.id ? " is-selected" : ""
                  }`}
                  style={item.id === "transparent" ? undefined : { background: item.css }}
                  onClick={() => captureWindowStore.setBackground(item.id)}
                />
              ))}
            </div>

            <label className="capture-window-field">
              <span className="capture-window-field-label">
                Padding
                <span>{state.padding}px</span>
              </span>
              <input
                type="range"
                min={0}
                max={160}
                step={4}
                value={state.padding}
                onChange={(e) => captureWindowStore.setPadding(Number(e.target.value))}
              />
            </label>

            <label className="capture-window-toggle-row">
              <span>Shadow</span>
              <input
                type="checkbox"
                className="capture-window-switch"
                checked={state.shadow}
                onChange={(e) => captureWindowStore.setShadow(e.target.checked)}
              />
            </label>

            <label className="capture-window-toggle-row">
              <span className="capture-window-toggle-copy">
                <span>Privacy</span>
                <span className="capture-window-toggle-hint">Redact thread titles in the sidebar.</span>
              </span>
              <input
                type="checkbox"
                className="capture-window-switch"
                checked={state.privacy}
                onChange={(e) => captureWindowStore.setPrivacy(e.target.checked)}
              />
            </label>

            {state.error ? <div className="capture-window-error">{state.error}</div> : null}
          </aside>
        </div>

        <footer className="capture-window-footer">
          <button type="button" className="capture-window-btn" onClick={() => void retake()} disabled={state.capturing}>
            <RefreshCw size={14} />
            Retake
          </button>
          <div className="capture-window-footer-actions">
            <button
              type="button"
              className="capture-window-btn"
              onClick={() => void handleSave()}
              disabled={!state.pngBase64 || state.capturing}
            >
              <Save size={14} />
              Save…
            </button>
            <button
              type="button"
              className="capture-window-btn is-primary"
              onClick={() => void handleCopy()}
              disabled={!state.pngBase64 || state.capturing}
            >
              <Copy size={14} />
              Copy
            </button>
          </div>
        </footer>
      </div>
    </div>
  );
}

export async function openCaptureWindow(): Promise<void> {
  // Capture first (modal closed), then open with the shot so chrome is never in the image.
  const privacy = captureWindowStore.getSnapshot().privacy;
  await runWindowCapture(privacy);
}
