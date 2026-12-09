import { isAgentHostedPage } from "./chat";
import type { ChatRequestMessage } from "../types";

export interface DpoPreferencePayload {
  prompt: ChatRequestMessage[];
  chosen: Array<{ role: "assistant"; content: string }>;
  rejected: Array<{ role: "assistant"; content: string }>;
  metadata: {
    schemaVersion: string;
    source: string;
    sessionId?: string;
    model?: string;
    extractedAt: string;
  };
}

const LOCAL_DPO_KEY = "athlonWebDpoPairs";

function appendLocalDpo(sample: DpoPreferencePayload) {
  try {
    const raw = window.localStorage.getItem(LOCAL_DPO_KEY);
    const list = raw ? (JSON.parse(raw) as DpoPreferencePayload[]) : [];
    list.push(sample);
    window.localStorage.setItem(LOCAL_DPO_KEY, JSON.stringify(list.slice(-500)));
  } catch (error) {
    console.error("本地保存 DPO 失败:", error);
  }
}

/** 优先写入 Agent 宿主 `/v1/training/dpo`；否则落本地 localStorage。 */
export async function submitPairwiseDpo(sample: DpoPreferencePayload): Promise<"server" | "local" | "failed"> {
  appendLocalDpo(sample);

  if (!isAgentHostedPage()) {
    return "local";
  }

  try {
    const response = await fetch(`${window.location.origin}/v1/training/dpo`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(sample),
    });
    if (!response.ok) {
      const text = await response.text();
      console.warn("DPO ingest rejected:", response.status, text);
      return "local";
    }
    return "server";
  } catch (error) {
    console.error("DPO ingest failed:", error);
    return "failed";
  }
}

export function buildPairwiseDpoSample(args: {
  prompt: ChatRequestMessage[];
  chosenContent: string;
  rejectedContent: string;
  sessionId?: string;
  model?: string;
}): DpoPreferencePayload {
  return {
    prompt: args.prompt,
    chosen: [{ role: "assistant", content: args.chosenContent }],
    rejected: [{ role: "assistant", content: args.rejectedContent }],
    metadata: {
      schemaVersion: "1",
      source: "athlon-web-pairwise",
      sessionId: args.sessionId,
      model: args.model,
      extractedAt: new Date().toISOString(),
    },
  };
}
