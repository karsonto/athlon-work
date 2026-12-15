export type ReasoningEffort = "off" | "low" | "high" | "max";

export const REASONING_OPTIONS = [
  { id: "off" as const, label: "Off", description: "不扩展思考" },
  { id: "low" as const, label: "Low", description: "少量思考" },
  { id: "high" as const, label: "High", description: "深度推理" },
  { id: "max" as const, label: "Max", description: "最大深度" },
] as const;

/** Visual order: Max at top → Off at bottom. */
export const REASONING_SLIDER_LEVELS = [...REASONING_OPTIONS].reverse();

export const DEFAULT_REASONING_EFFORT: ReasoningEffort = "high";

export function normalizeReasoningEffort(effort: string | null | undefined): ReasoningEffort {
  if (!effort) {
    return DEFAULT_REASONING_EFFORT;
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
      return DEFAULT_REASONING_EFFORT;
  }
}

export function reasoningEffortIndex(effort: string): number {
  const index = REASONING_OPTIONS.findIndex((item) => item.id === effort);
  return index >= 0 ? index : 2;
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
