/** Chat / settings base font size in CSS px (matches UiSettings.FontSize*). */
export const UI_FONT_SIZE_MIN = 12;
export const UI_FONT_SIZE_MAX = 20;
export const UI_FONT_SIZE_DEFAULT = 14;

export function clampUiFontSize(value: unknown): number {
  const n = typeof value === "number" ? value : Number(value);
  if (!Number.isFinite(n)) return UI_FONT_SIZE_DEFAULT;
  return Math.min(UI_FONT_SIZE_MAX, Math.max(UI_FONT_SIZE_MIN, Math.round(n)));
}

/**
 * Apply immediately for the whole React shell (settings + chat).
 * Uses root font-size + zoom so hardcoded px in feature CSS still scales.
 */
export function applyUiFontSize(value: unknown): number {
  const px = clampUiFontSize(value);
  const scale = px / UI_FONT_SIZE_DEFAULT;
  const root = document.documentElement;
  root.style.setProperty("--app-font-size", `${px}px`);
  root.style.setProperty("--app-font-scale", String(scale));
  root.style.fontSize = `${px}px`;

  const shell =
    (document.querySelector(".shell-app-root") as HTMLElement | null) ??
    (document.getElementById("chat-root") as HTMLElement | null);
  if (shell) {
    shell.style.zoom = scale === 1 ? "" : String(scale);
  }

  return px;
}
