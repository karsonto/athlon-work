import type { AppSettings, ChatRequestMessage } from "../types";
import { applyReasoningEffort, normalizeReasoningEffort } from "./reasoning";
import { readReasoningDelta, ThinkingStreamSplitter } from "./thinkingStream";

interface StreamHandlers {
  onChunk: (chunk: string) => void;
  onReasoningChunk?: (chunk: string) => void;
}

export function isAbortError(error: unknown) {
  return error instanceof Error && error.name === "AbortError";
}

/** Page opened from Lingshu Agent's loopback static server. */
export function isAgentHostedPage() {
  return typeof window !== "undefined" && window.location.port === "6888";
}

function resolveChatTarget(settings: AppSettings) {
  const apiKey = settings.apiKey.trim();
  const headers: Record<string, string> = {
    "Content-Type": "application/json",
  };
  if (apiKey) {
    headers.Authorization = `Bearer ${apiKey}`;
    return { url: settings.apiUrl, headers, usesAgentProxy: false };
  }

  if (isAgentHostedPage()) {
    return {
      url: `${window.location.origin}/v1/chat/completions`,
      headers,
      usesAgentProxy: true,
    };
  }

  throw new Error("请先在设置中填写 API Key");
}

/**
 * Agent proxy overwrites `model` with the desktop-configured name. Apply the dual
 * SGLang-compatible thinking fields so DeepSeek/Qwen backends both receive them.
 */
function modelForReasoning(settings: AppSettings, usesAgentProxy: boolean) {
  return usesAgentProxy ? "athlon-coder" : settings.model;
}

function processDataLine(
  line: string,
  handlers: StreamHandlers,
  splitter: ThinkingStreamSplitter | null,
  state: { sawDedicatedReasoning: boolean },
) {
  if (!line.startsWith("data:")) {
    return;
  }

  const payload = line.slice(5).trim();
  if (!payload || payload === "[DONE]") {
    return;
  }

  try {
    const parsed = JSON.parse(payload) as {
      choices?: Array<{ delta?: Record<string, unknown> }>;
    };
    const delta = parsed.choices?.[0]?.delta;
    const reasoning = readReasoningDelta(delta);
    if (reasoning && handlers.onReasoningChunk) {
      state.sawDedicatedReasoning = true;
      splitter?.allowOutsideAsContent();
      handlers.onReasoningChunk(reasoning);
    }

    const content = typeof delta?.content === "string" ? delta.content : "";
    if (!content) {
      return;
    }

    if (splitter && handlers.onReasoningChunk) {
      splitter.push(content, handlers.onChunk, handlers.onReasoningChunk);
      return;
    }

    handlers.onChunk(content);
  } catch (error) {
    console.error("解析流式响应失败:", error);
  }
}

export async function streamChatCompletion(
  settings: AppSettings,
  messages: ChatRequestMessage[],
  handlers: StreamHandlers,
  signal: AbortSignal | undefined,
  reasoningEffort: string,
  options?: { temperature?: number },
) {
  const { url, headers, usesAgentProxy } = resolveChatTarget(settings);
  const temperature = options?.temperature ?? settings.temperature;
  const effort = normalizeReasoningEffort(reasoningEffort);
  const thinkingEnabled = effort !== "off";

  const body: Record<string, unknown> = {
    model: settings.model,
    messages,
    temperature,
    max_tokens: settings.maxTokens,
    stream: true,
  };
  applyReasoningEffort(body, modelForReasoning(settings, usesAgentProxy), effort);

  const response = await fetch(url, {
    method: "POST",
    headers,
    signal,
    body: JSON.stringify(body),
  });

  if (!response.ok || !response.body) {
    throw new Error(`HTTP error! status: ${response.status}`);
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder("utf-8");
  let buffer = "";
  const splitter = thinkingEnabled ? new ThinkingStreamSplitter(true) : null;
  const state = { sawDedicatedReasoning: false };

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) {
        break;
      }

      buffer += decoder.decode(value, { stream: true });
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";

      for (const rawLine of lines) {
        processDataLine(rawLine.trim(), handlers, splitter, state);
      }
    }

    buffer += decoder.decode();
    if (buffer.trim()) {
      processDataLine(buffer.trim(), handlers, splitter, state);
    }

    if (splitter && handlers.onReasoningChunk) {
      splitter.complete(handlers.onChunk, handlers.onReasoningChunk);
    }
  } finally {
    reader.releaseLock();
  }
}
