import {
  useCallback,
  useEffect,
  useRef,
  useSyncExternalStore,
  type PointerEvent as ReactPointerEvent,
} from "react";
import { Circle, Pause, Play, Save, Square, Video, X } from "lucide-react";
import { ipcClient } from "../../protocol/ipc";
import { recordWindowStore } from "../../state/recordWindowStore";

const TARGET_FPS = 8;
const FRAME_INTERVAL_MS = Math.round(1000 / TARGET_FPS);
const MAX_DURATION_MS = 3 * 60 * 1000;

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

function pickMimeType(): string {
  const candidates = [
    "video/webm;codecs=vp9",
    "video/webm;codecs=vp8",
    "video/webm",
  ];
  for (const type of candidates) {
    if (typeof MediaRecorder !== "undefined" && MediaRecorder.isTypeSupported?.(type)) {
      return type;
    }
  }
  return "video/webm";
}

function formatElapsed(ms: number): string {
  const total = Math.max(0, Math.floor(ms / 1000));
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${String(s).padStart(2, "0")}`;
}

async function blobToBase64(blob: Blob): Promise<string> {
  const buffer = await blob.arrayBuffer();
  let binary = "";
  const bytes = new Uint8Array(buffer);
  for (let i = 0; i < bytes.length; i++) binary += String.fromCharCode(bytes[i]!);
  return btoa(binary);
}

async function loadPng(base64: string): Promise<HTMLImageElement> {
  const img = new Image();
  img.decoding = "async";
  await new Promise<void>((resolve, reject) => {
    img.onload = () => resolve();
    img.onerror = () => reject(new Error("Failed to decode frame"));
    img.src = `data:image/png;base64,${base64}`;
  });
  return img;
}

export function RecordWindowToolbar() {
  const state = useSyncExternalStore(
    recordWindowStore.subscribe,
    recordWindowStore.getSnapshot,
    recordWindowStore.getSnapshot
  );

  const panelRef = useRef<HTMLDivElement>(null);
  const dragRef = useRef<{ ox: number; oy: number; sx: number; sy: number } | null>(null);
  const recorderRef = useRef<MediaRecorder | null>(null);
  const chunksRef = useRef<Blob[]>([]);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const loopAbortRef = useRef<AbortController | null>(null);
  const elapsedTimerRef = useRef<number | null>(null);
  const startedAtRef = useRef<number>(0);
  const accruedMsRef = useRef<number>(0);
  const blobRef = useRef<Blob | null>(null);

  const clearElapsedTimer = () => {
    if (elapsedTimerRef.current != null) {
      window.clearInterval(elapsedTimerRef.current);
      elapsedTimerRef.current = null;
    }
  };

  const applyPrivacy = useCallback((on: boolean) => {
    const root = document.documentElement;
    if (on) root.dataset.capturePrivacy = "1";
    else delete root.dataset.capturePrivacy;
  }, []);

  const stopLoop = useCallback(async (): Promise<Blob | null> => {
    loopAbortRef.current?.abort();
    loopAbortRef.current = null;
    clearElapsedTimer();
    applyPrivacy(false);

    const recorder = recorderRef.current;
    recorderRef.current = null;
    if (!recorder || recorder.state === "inactive") {
      return blobRef.current;
    }

    const blob = await new Promise<Blob | null>((resolve) => {
      recorder.addEventListener(
        "stop",
        () => {
          const out = new Blob(chunksRef.current, { type: recorder.mimeType || "video/webm" });
          chunksRef.current = [];
          resolve(out.size > 0 ? out : null);
        },
        { once: true }
      );
      try {
        if (recorder.state === "paused") recorder.resume();
        recorder.stop();
      } catch {
        resolve(blobRef.current);
      }
    });

    if (blob) {
      blobRef.current = blob;
      recordWindowStore.setHasRecording(true);
    }
    return blob;
  }, [applyPrivacy]);

  const captureFrame = useCallback(
    async (canvas: HTMLCanvasElement, ctx: CanvasRenderingContext2D, privacy: boolean) => {
      const panel = panelRef.current;
      if (panel) panel.style.visibility = "hidden";
      const prev = document.documentElement.dataset.capturePrivacy;
      try {
        if (privacy) document.documentElement.dataset.capturePrivacy = "1";
        await waitFrames(1);
        const res = await ipcClient.invoke<CaptureResponse>("shell.captureWindow");
        if (!res?.pngBase64) throw new Error("Capture returned no image");
        const img = await loadPng(res.pngBase64);
        if (canvas.width !== img.naturalWidth || canvas.height !== img.naturalHeight) {
          canvas.width = img.naturalWidth;
          canvas.height = img.naturalHeight;
        }
        ctx.drawImage(img, 0, 0);
      } finally {
        if (panel) panel.style.visibility = "";
        if (prev) document.documentElement.dataset.capturePrivacy = prev;
        else if (!privacy) delete document.documentElement.dataset.capturePrivacy;
      }
    },
    []
  );

  const startRecording = useCallback(async () => {
    try {
      blobRef.current = null;
      chunksRef.current = [];
      accruedMsRef.current = 0;
      recordWindowStore.setElapsedMs(0);
      recordWindowStore.setHasRecording(false);

      const canvas = document.createElement("canvas");
      canvasRef.current = canvas;
      const ctx = canvas.getContext("2d");
      if (!ctx) throw new Error("Canvas unavailable");

      applyPrivacy(state.privacy);
      await captureFrame(canvas, ctx, state.privacy);

      const stream = canvas.captureStream(TARGET_FPS);
      const mimeType = pickMimeType();
      const recorder = new MediaRecorder(stream, mimeType ? { mimeType } : undefined);
      recorder.ondataavailable = (event) => {
        if (event.data && event.data.size > 0) chunksRef.current.push(event.data);
      };
      recorder.start(250);
      recorderRef.current = recorder;

      const abort = new AbortController();
      loopAbortRef.current = abort;
      startedAtRef.current = Date.now();
      recordWindowStore.setPhase("recording");

      clearElapsedTimer();
      elapsedTimerRef.current = window.setInterval(() => {
        const live = Date.now() - startedAtRef.current + accruedMsRef.current;
        recordWindowStore.setElapsedMs(live);
        if (live >= MAX_DURATION_MS) {
          void (async () => {
            await stopLoop();
            recordWindowStore.setPhase("idle");
          })();
        }
      }, 250);

      void (async () => {
        while (!abort.signal.aborted) {
          const tick = Date.now();
          if (recordWindowStore.getSnapshot().phase !== "recording") {
            await sleep(120);
            continue;
          }
          try {
            await captureFrame(canvas, ctx, recordWindowStore.getSnapshot().privacy);
          } catch (error) {
            if (!abort.signal.aborted) {
              recordWindowStore.setError(error instanceof Error ? error.message : String(error));
              await stopLoop();
            }
            return;
          }
          const spent = Date.now() - tick;
          await sleep(Math.max(0, FRAME_INTERVAL_MS - spent));
        }
      })();
    } catch (error) {
      applyPrivacy(false);
      recordWindowStore.setError(error instanceof Error ? error.message : String(error));
    }
  }, [applyPrivacy, captureFrame, state.privacy, stopLoop]);

  const pauseRecording = useCallback(() => {
    const recorder = recorderRef.current;
    if (!recorder || recorder.state !== "recording") return;
    try {
      recorder.pause();
    } catch {
      /* ignore */
    }
    accruedMsRef.current += Date.now() - startedAtRef.current;
    clearElapsedTimer();
    recordWindowStore.setPhase("paused");
    recordWindowStore.setElapsedMs(accruedMsRef.current);
  }, []);

  const resumeRecording = useCallback(() => {
    const recorder = recorderRef.current;
    if (!recorder || recorder.state !== "paused") return;
    try {
      recorder.resume();
    } catch {
      /* ignore */
    }
    startedAtRef.current = Date.now();
    recordWindowStore.setPhase("recording");
    clearElapsedTimer();
    elapsedTimerRef.current = window.setInterval(() => {
      const live = Date.now() - startedAtRef.current + accruedMsRef.current;
      recordWindowStore.setElapsedMs(live);
      if (live >= MAX_DURATION_MS) {
        void (async () => {
          await stopLoop();
          recordWindowStore.setPhase("idle");
        })();
      }
    }, 250);
  }, [stopLoop]);

  const handleStop = useCallback(async () => {
    await stopLoop();
    recordWindowStore.setPhase("idle");
  }, [stopLoop]);

  const handleSave = useCallback(async () => {
    try {
      let blob = blobRef.current;
      if (recordWindowStore.getSnapshot().phase !== "idle") {
        blob = await stopLoop();
        recordWindowStore.setPhase("idle");
      }
      if (!blob) throw new Error("Nothing to save yet — start recording first");
      const base64 = await blobToBase64(blob);
      await ipcClient.invoke("shell.saveCaptureVideo", {
        videoBase64: base64,
        mimeType: blob.type || "video/webm",
        fileName: `athlon-record-${Date.now()}.webm`,
      });
    } catch (error) {
      recordWindowStore.setError(error instanceof Error ? error.message : String(error));
    }
  }, [stopLoop]);

  const handleClose = useCallback(async () => {
    await stopLoop();
    blobRef.current = null;
    recordWindowStore.close();
  }, [stopLoop]);

  useEffect(() => {
    return () => {
      loopAbortRef.current?.abort();
      clearElapsedTimer();
      applyPrivacy(false);
      try {
        if (recorderRef.current && recorderRef.current.state !== "inactive") {
          recorderRef.current.stop();
        }
      } catch {
        /* ignore */
      }
    };
  }, [applyPrivacy]);

  useEffect(() => {
    if (!state.open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") void handleClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [handleClose, state.open]);

  const onDragPointerDown = (event: ReactPointerEvent<HTMLDivElement>) => {
    if ((event.target as HTMLElement).closest("button")) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    dragRef.current = {
      ox: event.clientX,
      oy: event.clientY,
      sx: state.x,
      sy: state.y,
    };
  };

  const onDragPointerMove = (event: ReactPointerEvent<HTMLDivElement>) => {
    const drag = dragRef.current;
    if (!drag) return;
    const dx = event.clientX - drag.ox;
    const dy = event.clientY - drag.oy;
    const nextX = Math.max(8, Math.min(window.innerWidth - 80, drag.sx + dx));
    const nextY = Math.max(8, Math.min(window.innerHeight - 48, drag.sy + dy));
    recordWindowStore.setPosition(nextX, nextY);
  };

  const onDragPointerUp = (event: ReactPointerEvent<HTMLDivElement>) => {
    dragRef.current = null;
    try {
      event.currentTarget.releasePointerCapture(event.pointerId);
    } catch {
      /* ignore */
    }
  };

  if (!state.open) return null;

  const isLive = state.phase === "recording";
  const isPaused = state.phase === "paused";

  return (
    <div
      ref={panelRef}
      className={`record-window-toolbar${isLive ? " is-recording" : ""}${isPaused ? " is-paused" : ""}`}
      role="dialog"
      aria-label="Record Window"
      style={{ left: state.x, top: state.y }}
    >
      <div
        className="record-window-toolbar-header"
        onPointerDown={onDragPointerDown}
        onPointerMove={onDragPointerMove}
        onPointerUp={onDragPointerUp}
        onPointerCancel={onDragPointerUp}
      >
        <div className="record-window-toolbar-title">
          <Video size={14} />
          <span>Record Window</span>
          <span className="record-window-elapsed" aria-live="polite">
            {formatElapsed(state.elapsedMs)}
          </span>
          {isLive ? <span className="record-window-dot" aria-hidden="true" /> : null}
        </div>
        <button
          type="button"
          className="record-window-icon-btn"
          aria-label="Close"
          onClick={() => void handleClose()}
        >
          <X size={14} />
        </button>
      </div>

      <div className="record-window-toolbar-actions">
        {state.phase === "idle" ? (
          <button
            type="button"
            className="record-window-btn is-primary"
            onClick={() => void startRecording()}
          >
            <Circle size={12} fill="currentColor" />
            Start
          </button>
        ) : null}
        {isLive ? (
          <>
            <button type="button" className="record-window-btn" onClick={pauseRecording}>
              <Pause size={13} />
              Pause
            </button>
            <button type="button" className="record-window-btn" onClick={() => void handleStop()}>
              <Square size={12} fill="currentColor" />
              Stop
            </button>
          </>
        ) : null}
        {isPaused ? (
          <>
            <button
              type="button"
              className="record-window-btn is-primary"
              onClick={resumeRecording}
            >
              <Play size={13} />
              Resume
            </button>
            <button type="button" className="record-window-btn" onClick={() => void handleStop()}>
              <Square size={12} fill="currentColor" />
              Stop
            </button>
          </>
        ) : null}
        <button
          type="button"
          className="record-window-btn"
          onClick={() => void handleSave()}
          disabled={state.phase === "idle" && !state.hasRecording}
        >
          <Save size={13} />
          Save…
        </button>
      </div>

      <label className="record-window-privacy">
        <input
          type="checkbox"
          checked={state.privacy}
          disabled={state.phase !== "idle"}
          onChange={(e) => recordWindowStore.setPrivacy(e.target.checked)}
        />
        Privacy
      </label>

      {state.error ? <div className="record-window-error">{state.error}</div> : null}
    </div>
  );
}

export function openRecordWindow(): void {
  recordWindowStore.open();
}
