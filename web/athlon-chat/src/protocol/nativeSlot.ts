import { useLayoutEffect, type RefObject } from "react";
import { ipcClient } from "./ipc";

/**
 * Rectangle (CSS px, relative to the shell WebView viewport) where a native WebView2 host
 * (browser or terminal) should be positioned by the desktop host. `visible: false` hides it.
 */
export interface NativeSlotRect {
  visible: boolean;
  x: number;
  y: number;
  width: number;
  height: number;
}

const HIDDEN: NativeSlotRect = { visible: false, x: 0, y: 0, width: 0, height: 0 };

let lastSent = "";

function sendRect(rect: NativeSlotRect): void {
  const key = JSON.stringify(rect);
  if (key === lastSent) return;
  lastSent = key;
  void ipcClient.invoke("shell.reportNativeSlot", { ...rect }).catch(() => {});
}

/** Test hook: forgets the last reported rectangle so the next report is always sent. */
export function resetNativeSlotReporterForTests(): void {
  lastSent = "";
}

/**
 * Reports the element's rectangle to the host while `active` is true, and reports hidden when
 * it becomes inactive or unmounts. Re-measures on resize and window resize.
 */
export function useNativeSlotReporter(ref: RefObject<HTMLElement | null>, active: boolean): void {
  useLayoutEffect(() => {
    if (!active) {
      sendRect(HIDDEN);
      return;
    }

    const measure = () => {
      const el = ref.current;
      if (!el) {
        sendRect(HIDDEN);
        return;
      }
      const r = el.getBoundingClientRect();
      if (r.width <= 0 || r.height <= 0) {
        sendRect(HIDDEN);
        return;
      }
      sendRect({
        visible: true,
        x: Math.round(r.left),
        y: Math.round(r.top),
        width: Math.round(r.width),
        height: Math.round(r.height),
      });
    };

    measure();
    const observer = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : null;
    if (observer && ref.current) observer.observe(ref.current);
    window.addEventListener("resize", measure);

    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", measure);
      sendRect(HIDDEN);
    };
  }, [ref, active]);
}
