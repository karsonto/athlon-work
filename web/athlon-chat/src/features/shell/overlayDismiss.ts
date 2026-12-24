export const OVERLAY_DISMISS_EVENT = "athlon:dismiss-overlays";

export function requestOverlayDismiss(): void {
  window.dispatchEvent(new Event(OVERLAY_DISMISS_EVENT));
}
