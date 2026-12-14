import { useEffect, useRef } from "react";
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

interface RecordCommandPayload {
  action?: string;
  privacy?: boolean;
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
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

async function reportState(): Promise<void> {
  const snap = recordWindowStore.getSnapshot();
  try {
    await ipcClient.invoke("shell.reportRecordState", {
      phase: snap.phase,
      elapsedMs: snap.elapsedMs,
      error: snap.error,
      hasRecording: snap.hasRecording,
      privacy: snap.privacy,
    });
  } catch {
    /* host may be unavailable in tests */
  }
}

/**
 * Headless capture/encode engine. The visible toolbar is a WPF floating window so it
 * can be dragged over the native right tools pane; this component only reacts to
 * `record.command` host events.
 */
export function RecordWindowEngine() {
  const recorderRef = useRef<MediaRecorder | null>(null);
  const chunksRef = useRef<Blob[]>([]);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const loopAbortRef = useRef<AbortController | null>(null);
  const elapsedTimerRef = useRef<number | null>(null);
  const startedAtRef = useRef<number>(0);
  const accruedMsRef = useRef<number>(0);
  const blobRef = useRef<Blob | null>(null);

  useEffect(() => {
    const clearElapsedTimer = () => {
      if (elapsedTimerRef.current != null) {
        window.clearInterval(elapsedTimerRef.current);
        elapsedTimerRef.current = null;
      }
    };

    const applyPrivacy = (on: boolean) => {
      const root = document.documentElement;
      if (on) root.dataset.capturePrivacy = "1";
      else delete root.dataset.capturePrivacy;
    };

    const stopLoop = async (): Promise<Blob | null> => {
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
            const out = new Blob(chunksRef.current, {
              type: recorder.mimeType || "video/webm",
            });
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
    };

    const captureFrame = async (
      canvas: HTMLCanvasElement,
      ctx: CanvasRenderingContext2D
    ) => {
      // Host masks the WPF toolbar rect inside shell.captureWindow.
      const res = await ipcClient.invoke<CaptureResponse>("shell.captureWindow");
      if (!res?.pngBase64) throw new Error("Capture returned no image");
      const img = await loadPng(res.pngBase64);
      if (canvas.width !== img.naturalWidth || canvas.height !== img.naturalHeight) {
        canvas.width = img.naturalWidth;
        canvas.height = img.naturalHeight;
      }
      ctx.drawImage(img, 0, 0);
    };

    const startElapsed = () => {
      clearElapsedTimer();
      elapsedTimerRef.current = window.setInterval(() => {
        const live = Date.now() - startedAtRef.current + accruedMsRef.current;
        recordWindowStore.setElapsedMs(live);
        void reportState();
        if (live >= MAX_DURATION_MS) {
          void (async () => {
            await stopLoop();
            recordWindowStore.setPhase("idle");
            await reportState();
          })();
        }
      }, 250);
    };

    const startRecording = async () => {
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

        applyPrivacy(recordWindowStore.getSnapshot().privacy);
        await captureFrame(canvas, ctx);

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
        await reportState();
        startElapsed();

        void (async () => {
          while (!abort.signal.aborted) {
            const tick = Date.now();
            if (recordWindowStore.getSnapshot().phase !== "recording") {
              await sleep(120);
              continue;
            }
            try {
              await captureFrame(canvas, ctx);
            } catch (error) {
              if (!abort.signal.aborted) {
                recordWindowStore.setError(
                  error instanceof Error ? error.message : String(error)
                );
                await stopLoop();
                await reportState();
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
        await reportState();
      }
    };

    const pauseRecording = () => {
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
      void reportState();
    };

    const resumeRecording = () => {
      const recorder = recorderRef.current;
      if (!recorder || recorder.state !== "paused") return;
      try {
        recorder.resume();
      } catch {
        /* ignore */
      }
      startedAtRef.current = Date.now();
      recordWindowStore.setPhase("recording");
      void reportState();
      startElapsed();
    };

    const handleStop = async () => {
      await stopLoop();
      recordWindowStore.setPhase("idle");
      await reportState();
    };

    const handleSave = async () => {
      try {
        let blob = blobRef.current;
        if (recordWindowStore.getSnapshot().phase !== "idle") {
          blob = await stopLoop();
          recordWindowStore.setPhase("idle");
          await reportState();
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
        await reportState();
      }
    };

    const handleClose = async () => {
      await stopLoop();
      blobRef.current = null;
      recordWindowStore.close();
      await reportState();
    };

    const onCommand = (payload: unknown) => {
      const data = (payload ?? {}) as RecordCommandPayload;
      const action = String(data.action ?? "").toLowerCase();
      if (typeof data.privacy === "boolean" && recordWindowStore.getSnapshot().phase === "idle") {
        recordWindowStore.setPrivacy(data.privacy);
      }

      switch (action) {
        case "start":
          void startRecording();
          break;
        case "pause":
          pauseRecording();
          break;
        case "resume":
          resumeRecording();
          break;
        case "stop":
          void handleStop();
          break;
        case "save":
          void handleSave();
          break;
        case "close":
          void handleClose();
          break;
        default:
          break;
      }
    };

    const unsubscribe = ipcClient.subscribeEvent("record.command", onCommand);
    return () => {
      unsubscribe();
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
  }, []);

  return null;
}

export function openRecordWindow(): void {
  void ipcClient.invoke("shell.openRecordWindow").catch(() => {});
}
