import { DEFAULT_SETTINGS } from "./config";
import {
  DEFAULT_REASONING_EFFORT,
  normalizeReasoningEffort,
  type ReasoningEffort,
} from "./reasoning";
import type {
  AppSettings,
  ChatMessage,
  ConversationHistoryItem,
  DocumentParseMode,
  FileAttachment,
} from "../types";

const HISTORY_KEY = "conversationHistoryList";
const SETTINGS_KEY = "appSettings";
const DOCUMENT_PARSE_MODE_KEY = "documentParseMode";
const REASONING_EFFORT_KEY = "reasoningEffort";
const DB_NAME = "athlon-web";
const DB_STORE = "kv";

let dbPromise: Promise<IDBDatabase> | null = null;

function openDb(): Promise<IDBDatabase> {
  if (!dbPromise) {
    dbPromise = new Promise<IDBDatabase>((resolve, reject) => {
      if (typeof indexedDB === "undefined") {
        reject(new Error("IndexedDB 不可用"));
        return;
      }
      const request = indexedDB.open(DB_NAME, 1);
      request.onupgradeneeded = () => {
        request.result.createObjectStore(DB_STORE);
      };
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    }).catch((error) => {
      dbPromise = null;
      throw error;
    });
  }
  return dbPromise;
}

async function idbRequest<T>(mode: IDBTransactionMode, run: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await openDb();
  return new Promise<T>((resolve, reject) => {
    const transaction = db.transaction(DB_STORE, mode);
    const request = run(transaction.objectStore(DB_STORE));
    transaction.oncomplete = () => resolve(request.result);
    transaction.onerror = () => reject(transaction.error ?? request.error);
    transaction.onabort = () => reject(transaction.error ?? request.error);
  });
}

function readLegacyHistory(): unknown {
  const raw = window.localStorage.getItem(HISTORY_KEY);
  return raw ? JSON.parse(raw) : undefined;
}

export async function loadHistory(): Promise<ConversationHistoryItem[]> {
  try {
    let stored = await idbRequest<unknown>("readonly", (store) => store.get(HISTORY_KEY));
    if (stored === undefined) {
      const legacy = readLegacyHistory();
      if (legacy !== undefined) {
        await idbRequest("readwrite", (store) => store.put(legacy, HISTORY_KEY));
        window.localStorage.removeItem(HISTORY_KEY);
        stored = legacy;
      }
    }
    return normalizeHistory(stored);
  } catch (error) {
    console.error("从 IndexedDB 加载历史记录失败，回退到 localStorage:", error);
    try {
      return normalizeHistory(readLegacyHistory());
    } catch (legacyError) {
      console.error("加载历史记录失败:", legacyError);
      return [];
    }
  }
}

function normalizeHistory(value: unknown): ConversationHistoryItem[] {
  if (!Array.isArray(value)) {
    return [];
  }

  const parsed = value as ConversationHistoryItem[];
  try {
    return parsed
      .map((item) => ({
        ...item,
        id: String(item.id),
        timestamp: typeof item.timestamp === "string" ? item.timestamp : new Date().toISOString(),
        messages: Array.isArray(item.messages)
          ? item.messages.map((message, index) => ({
              id: message.id ?? `${String(item.id)}-${index}`,
              role: message.role,
              content: message.content ?? "",
              reasoning:
                typeof (message as Partial<ChatMessage>).reasoning === "string"
                  ? (message as ChatMessage).reasoning
                  : undefined,
              responseTimeMs:
                typeof (message as Partial<ChatMessage>).responseTimeMs === "number"
                  ? (message as ChatMessage).responseTimeMs
                  : undefined,
              attachments: normalizeAttachments(message.attachments),
              documentParseMode: normalizeDocumentParseMode(message.documentParseMode),
            }))
          : [],
      }))
      .filter((item) => item.messages.length > 0);
  } catch (error) {
    console.error("加载历史记录失败:", error);
    return [];
  }
}

function normalizeAttachments(value: unknown): FileAttachment[] | undefined {
  if (!Array.isArray(value) || value.length === 0) {
    return undefined;
  }

  const attachments = value
    .map((item, index) => {
      if (!item || typeof item !== "object") {
        return null;
      }

      const candidate = item as Partial<FileAttachment>;
      const kind = candidate.kind === "image" ? "image" : "text";
      const role = normalizeAttachmentRole(candidate.role);
      return {
        id: candidate.id ?? `attachment-${index}`,
        name: candidate.name ?? `附件-${index + 1}`,
        size: typeof candidate.size === "number" ? candidate.size : 0,
        type: candidate.type ?? (kind === "image" ? "image/*" : "text/plain"),
        kind,
        content: typeof candidate.content === "string" ? candidate.content : "",
        sourceFileName: typeof candidate.sourceFileName === "string" ? candidate.sourceFileName : undefined,
        sourcePage: typeof candidate.sourcePage === "number" ? candidate.sourcePage : undefined,
        role,
        summary: typeof candidate.summary === "string" ? candidate.summary : undefined,
      } satisfies FileAttachment;
    })
    .filter((item): item is FileAttachment => Boolean(item));

  return attachments.length > 0 ? attachments : undefined;
}

function normalizeAttachmentRole(value: unknown): FileAttachment["role"] {
  return value === "document_text" ||
    value === "page_preview" ||
    value === "embedded_image" ||
    value === "raw_upload"
    ? value
    : undefined;
}

function normalizeDocumentParseMode(value: unknown): DocumentParseMode | undefined {
  return value === "text_only" || value === "smart_visual" || value === "all_visual"
    ? value
    : undefined;
}

export async function saveHistory(history: ConversationHistoryItem[]): Promise<boolean> {
  try {
    await idbRequest("readwrite", (store) => store.put(history, HISTORY_KEY));
    return true;
  } catch (error) {
    console.error("保存历史记录到 IndexedDB 失败，回退到 localStorage:", error);
  }
  try {
    window.localStorage.setItem(HISTORY_KEY, JSON.stringify(history));
    return true;
  } catch (error) {
    console.error("保存历史记录失败:", error);
    return false;
  }
}

export function loadSettings(): AppSettings {
  try {
    const raw = window.localStorage.getItem(SETTINGS_KEY);
    if (!raw) {
      return DEFAULT_SETTINGS;
    }

    const parsed = JSON.parse(raw) as Partial<AppSettings>;
    const normalizedTemperature = Number(parsed.temperature);
    const normalizedMaxTokens = Number(parsed.maxTokens);
    const normalizedPairwise = Number(parsed.pairwiseSampleRate);

    return {
      apiUrl: parsed.apiUrl || DEFAULT_SETTINGS.apiUrl,
      apiKey: typeof parsed.apiKey === "string" ? parsed.apiKey : DEFAULT_SETTINGS.apiKey,
      model: parsed.model || DEFAULT_SETTINGS.model,
      temperature: Number.isFinite(normalizedTemperature)
        ? normalizedTemperature
        : DEFAULT_SETTINGS.temperature,
      maxTokens: Number.isFinite(normalizedMaxTokens)
        ? normalizedMaxTokens
        : DEFAULT_SETTINGS.maxTokens,
      pairwiseSampleRate: Number.isFinite(normalizedPairwise)
        ? Math.min(1, Math.max(0, normalizedPairwise))
        : DEFAULT_SETTINGS.pairwiseSampleRate,
    };
  } catch (error) {
    console.error("加载设置失败:", error);
    return DEFAULT_SETTINGS;
  }
}

export function saveSettings(settings: AppSettings) {
  try {
    window.localStorage.setItem(SETTINGS_KEY, JSON.stringify(settings));
    return true;
  } catch (error) {
    console.error("保存设置失败:", error);
    return false;
  }
}

export function clearSettingsStorage() {
  window.localStorage.removeItem(SETTINGS_KEY);
}

export function loadDocumentParseMode(): DocumentParseMode {
  try {
    const raw = window.localStorage.getItem(DOCUMENT_PARSE_MODE_KEY);
    return normalizeDocumentParseMode(raw) ?? "smart_visual";
  } catch (error) {
    console.error("加载文档解析模式失败:", error);
    return "smart_visual";
  }
}

export function saveDocumentParseMode(mode: DocumentParseMode) {
  try {
    window.localStorage.setItem(DOCUMENT_PARSE_MODE_KEY, mode);
    return true;
  } catch (error) {
    console.error("保存文档解析模式失败:", error);
    return false;
  }
}

export function loadReasoningEffort(): ReasoningEffort {
  try {
    return normalizeReasoningEffort(window.localStorage.getItem(REASONING_EFFORT_KEY));
  } catch (error) {
    console.error("加载推理强度失败:", error);
    return DEFAULT_REASONING_EFFORT;
  }
}

export function saveReasoningEffort(effort: ReasoningEffort) {
  try {
    window.localStorage.setItem(REASONING_EFFORT_KEY, effort);
    return true;
  } catch (error) {
    console.error("保存推理强度失败:", error);
    return false;
  }
}
