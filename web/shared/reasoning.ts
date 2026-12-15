/**
 * Shared Athlon UI reasoning effort (off/low/high/max).
 * Keep in sync with Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper.
 */

export type ReasoningEffort = "off" | "low" | "high" | "max";

export type ReasoningOption = {
  id: ReasoningEffort;
  label: string;
  description: string;
};

export const REASONING_OPTIONS: readonly ReasoningOption[] = [
  { id: "off", label: "Off", description: "不扩展思考" },
  { id: "low", label: "Low", description: "少量思考" },
  { id: "high", label: "High", description: "深度推理" },
  { id: "max", label: "Max", description: "最大深度" },
] as const;

/** Visual order: Max at top → Off at bottom. */
export const REASONING_SLIDER_LEVELS: readonly ReasoningOption[] = [...REASONING_OPTIONS].reverse();

export const DEFAULT_REASONING_EFFORT: ReasoningEffort = "high";

export function normalizeReasoningEffort(
  effort: string | null | undefined,
  fallback: ReasoningEffort = DEFAULT_REASONING_EFFORT,
): ReasoningEffort {
  if (!effort) {
    return fallback;
  }

  switch (effort.trim().toLowerCase()) {
    case "off":
    case "none":
    case "disabled":
      return "off";
    case "low":
    case "minimal":
      return "low";
    case "max":
    case "xhigh":
    case "ultra":
      return "max";
    case "medium":
    case "high":
      return "high";
    default:
      return fallback;
  }
}

export function reasoningEffortIndex(effort: string | null | undefined): number {
  const normalized = normalizeReasoningEffort(effort);
  const index = REASONING_OPTIONS.findIndex((item) => item.id === normalized);
  return index >= 0 ? index : 2;
}

export function resolveReasoningOption(effort: string | null | undefined): ReasoningOption {
  const normalized = normalizeReasoningEffort(effort);
  return REASONING_OPTIONS.find((item) => item.id === normalized) ?? REASONING_OPTIONS[2];
}

/** Map pointer Y on a vertical track (top=Max … bottom=Off) to an effort. */
export function reasoningEffortFromClientY(clientY: number, track: HTMLElement): ReasoningEffort {
  const rect = track.getBoundingClientRect();
  const ratio = 1 - Math.min(1, Math.max(0, (clientY - rect.top) / Math.max(rect.height, 1)));
  const nextIndex = Math.round(ratio * (REASONING_OPTIONS.length - 1));
  const clamped = Math.max(0, Math.min(REASONING_OPTIONS.length - 1, nextIndex));
  return REASONING_OPTIONS[clamped].id;
}

/** Keyboard adjustment for a vertical reasoning slider. Returns null when key is unrelated. */
export function reasoningEffortFromKeyboard(
  key: string,
  currentIndex: number,
): ReasoningEffort | null {
  let nextIndex = currentIndex;
  if (key === "ArrowUp" || key === "PageUp") nextIndex += 1;
  else if (key === "ArrowDown" || key === "PageDown") nextIndex -= 1;
  else if (key === "Home") nextIndex = 0;
  else if (key === "End") nextIndex = REASONING_OPTIONS.length - 1;
  else return null;
  const clamped = Math.max(0, Math.min(REASONING_OPTIONS.length - 1, nextIndex));
  return REASONING_OPTIONS[clamped].id;
}

function isDeepSeek(modelName: string) {
  return modelName.toLowerCase().includes("deepseek");
}

function isQwen(modelName: string) {
  const name = modelName.toLowerCase();
  return name.includes("qwen") || name.includes("qwq");
}

function isFrontierCloudModel(modelName: string) {
  const name = modelName.trim().toLowerCase();
  return (
    name.startsWith("gpt-") ||
    name.startsWith("chatgpt-") ||
    name.startsWith("o1") ||
    name.startsWith("o3") ||
    name.startsWith("o4") ||
    name.startsWith("claude") ||
    name.startsWith("gemini") ||
    name.startsWith("mistral") ||
    name.startsWith("command-") ||
    name.startsWith("sonar")
  );
}

export function supportsReasoningEffort(modelName: string | null | undefined) {
  if (!modelName?.trim()) {
    return false;
  }
  if (isDeepSeek(modelName) || isQwen(modelName)) {
    return true;
  }
  return !isFrontierCloudModel(modelName);
}

function toQwenEffort(effort: ReasoningEffort) {
  switch (effort) {
    case "low":
      return "low";
    case "max":
      return "xhigh";
    default:
      return "medium";
  }
}

/**
 * Maps Athlon UI reasoning effort onto provider-specific chat-completion fields
 * (mirrors Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper).
 */
export function applyReasoningEffort(
  payload: Record<string, unknown>,
  modelName: string | null | undefined,
  effort: string | null | undefined,
) {
  if (!supportsReasoningEffort(modelName)) {
    return;
  }

  const normalized = normalizeReasoningEffort(effort);
  const model = modelName ?? "";

  if (isDeepSeek(model)) {
    if (normalized === "off") {
      payload.thinking = { type: "disabled" };
      payload.reasoning_effort = "none";
      return;
    }
    payload.thinking = { type: "enabled" };
    payload.reasoning_effort = normalized;
    return;
  }

  if (isQwen(model)) {
    if (normalized === "off") {
      payload.enable_thinking = false;
      payload.chat_template_kwargs = { enable_thinking: false };
      return;
    }
    const qwenEffort = toQwenEffort(normalized);
    payload.enable_thinking = true;
    payload.reasoning_effort = qwenEffort;
    payload.chat_template_kwargs = {
      enable_thinking: true,
      reasoning_effort: qwenEffort,
    };
    return;
  }

  // SGLang / gateway alias (athlon-coder, etc.)
  if (normalized === "off") {
    payload.thinking = { type: "disabled" };
    payload.reasoning_effort = "none";
    payload.enable_thinking = false;
    payload.chat_template_kwargs = { enable_thinking: false };
    return;
  }

  const qwenEffort = toQwenEffort(normalized);
  payload.thinking = { type: "enabled" };
  payload.reasoning_effort = normalized;
  payload.enable_thinking = true;
  payload.chat_template_kwargs = {
    enable_thinking: true,
    reasoning_effort: qwenEffort,
  };
}
