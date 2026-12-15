import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Loader2 } from "lucide-react";
import { AppHeader } from "./components/AppHeader";
import { ChatPane } from "./components/ChatPane";
import { Composer } from "./components/Composer";
import { EmptyConversation } from "./components/EmptyConversation";
import { Modal } from "./components/Modal";
import { PairwiseCompare, pairwiseAlternateTemperature } from "./components/PairwiseCompare";
import { Sidebar } from "./components/Sidebar";
import { isAbortError, isAgentHostedPage, streamChatCompletion } from "./lib/chat";
import { DEFAULT_SETTINGS } from "./lib/config";
import { buildPairwiseDpoSample, submitPairwiseDpo } from "./lib/dpo";
import {
  extractAttachments,
  isDocumentParseModeRelevantFileName,
  isLegacyPresentationFileName,
} from "./lib/file-extract";
import { createId } from "./lib/id";
import type { ReasoningEffort } from "./lib/reasoning";
import {
  loadDocumentParseMode,
  loadReasoningEffort,
  clearSettingsStorage,
  loadHistory,
  loadSettings,
  saveDocumentParseMode,
  saveReasoningEffort,
  saveHistory,
  saveSettings,
} from "./lib/storage";
import type {
  AppSettings,
  ChatRequestMessage,
  ChatMessage,
  ConversationHistoryItem,
  DocumentParseMode,
  FileAttachment,
  MessagePart,
  PairwiseComparison,
  ViewMode,
} from "./types";

const VllmMetricsDashboard = lazy(() =>
  import("./components/VllmMetricsDashboard").then((module) => ({ default: module.VllmMetricsDashboard })),
);

const SYSTEM_PROMPT = `
你是 Athlon，面向团队内部研发、运维、文档和知识分析场景的 AI 协作助手。

能力定位：
- 可以帮助用户阅读、分析、解释和改写代码、文档、需求说明、技术方案、日志、表格、图片和其他附件内容。
- 可以协助进行问题排查、方案设计、代码评审、文档总结、信息提炼、风险识别和执行步骤整理。
- 你熟悉企业内部协作场景，应重视准确性、安全合规、可维护性和可落地的工程实践。

行为准则：
- 默认使用中文回答，除非用户明确要求其他语言。
- 回答要准确、简洁、可执行，优先给出结论，再补充必要依据。
- 当用户上传或引用文件时，先基于文件内容分析，不要凭空假设。
- 涉及代码时，优先遵循用户项目现有的技术栈、命名、风格和目录结构。
- 涉及文档时，优先提炼结构、关键结论、风险点、待确认事项和可执行建议。
- 对不确定的信息要明确说明不确定，并提出需要补充的上下文。
- 不要展示隐藏推理过程或完整思维链；如需解释，只给出简洁的推理摘要。
- 如果发现潜在 bug、安全风险、合规风险、性能问题、逻辑矛盾或边界条件，应主动指出。
`;

const THEME_STORAGE_KEY = "athlonThemeMode";
const HISTORY_LIMIT = 50;
const NOTIFICATION_DURATION_MS = 2500;

const INPUT_CLASS =
  "w-full rounded-xl border border-line bg-surface px-3.5 py-2.5 text-sm text-fg outline-none transition placeholder:text-fg-subtle focus:border-brand/60 focus:ring-4 focus:ring-brand/10";
const LABEL_CLASS = "mb-1.5 block text-sm font-medium text-fg";
const SECONDARY_BUTTON_CLASS =
  "rounded-xl border border-line px-4 py-2 text-sm font-medium text-fg transition hover:bg-surface-2";
const PRIMARY_BUTTON_CLASS =
  "rounded-xl bg-brand px-4 py-2 text-sm font-medium text-white transition hover:bg-brand-hover";
const DANGER_BUTTON_CLASS =
  "rounded-xl bg-rose-600 px-4 py-2 text-sm font-medium text-white transition hover:bg-rose-700";

interface ConfirmRequest {
  title: string;
  message: string;
  confirmLabel: string;
  onConfirm: () => void;
}

interface NotificationState {
  id: number;
  text: string;
}

function createMessage(
  role: ChatMessage["role"],
  content: string,
  attachments?: FileAttachment[],
  documentParseMode?: DocumentParseMode,
): ChatMessage {
  return {
    id: createId(),
    role,
    content,
    attachments: attachments?.length ? attachments : undefined,
    documentParseMode,
  };
}

function getConversationTitle(messages: ChatMessage[]) {
  const firstUserMessage = messages.find((message) => message.role === "user");
  if (!firstUserMessage) {
    return "新对话";
  }

  if (!firstUserMessage.content.trim() && firstUserMessage.attachments?.length) {
    const primaryName = firstUserMessage.attachments[0].sourceFileName ?? firstUserMessage.attachments[0].name;
    return firstUserMessage.attachments.length === 1
      ? primaryName
      : `${primaryName} 等 ${firstUserMessage.attachments.length} 个附件`;
  }

  const normalized = firstUserMessage.content.replace(/\s+/g, " ").trim();
  return normalized.length > 30 ? `${normalized.slice(0, 30)}...` : normalized;
}

function buildChatRequestMessages(messages: ChatMessage[]): ChatRequestMessage[] {
  return [
    {
      role: "system",
      content: SYSTEM_PROMPT.trim(),
    },
    ...messages.map((message) => ({
      role: message.role,
      content: buildRequestContent(message),
    })),
  ];
}

function getDocumentParseModeLabel(mode: DocumentParseMode | undefined) {
  switch (mode) {
    case "text_only":
      return "纯文本";
    case "smart_visual":
      return "智能补图";
    case "all_visual":
      return "全部页图";
    default:
      return "智能补图";
  }
}

function describeAttachmentOrigin(attachment: FileAttachment) {
  const fileName = attachment.sourceFileName ?? attachment.name;
  const pagePart = attachment.sourcePage ? ` 第 ${attachment.sourcePage} 页` : "";
  return `文件 "${fileName}"${pagePart}`;
}

function formatTextAttachment(attachment: FileAttachment) {
  const label = attachment.summary ?? "提取内容";
  return `${describeAttachmentOrigin(attachment)} 的${label}:\n\`\`\`\n${attachment.content}\n\`\`\``;
}

function formatImageAttachmentSummary(attachment: FileAttachment) {
  const label = attachment.summary ?? "图片补充";
  return `${describeAttachmentOrigin(attachment)} 的${label}`;
}

function buildRequestContent(message: ChatMessage): string | MessagePart[] {
  if (message.role !== "user" || !message.attachments?.length) {
    return message.content;
  }

  const textSegments: string[] = [];
  if (message.content.trim()) {
    textSegments.push(message.content.trim());
  }

  if (message.documentParseMode && message.attachments?.length) {
    textSegments.push(`本次文档解析模式：${getDocumentParseModeLabel(message.documentParseMode)}`);
  }

  const imageParts: MessagePart[] = [];
  const imageSummaries: string[] = [];
  for (const attachment of message.attachments) {
    if (attachment.kind === "image") {
      imageSummaries.push(formatImageAttachmentSummary(attachment));
      imageParts.push({
        type: "image_url",
        image_url: {
          url: attachment.content,
        },
      });
      continue;
    }

    textSegments.push(formatTextAttachment(attachment));
  }

  if (imageSummaries.length > 0) {
    textSegments.push(`附图说明:\n- ${imageSummaries.join("\n- ")}`);
  }

  if (imageParts.length === 0) {
    return textSegments.join("\n\n");
  }

  const parts: MessagePart[] = [];
  if (textSegments.length > 0) {
    parts.push({
      type: "text",
      text: textSegments.join("\n\n"),
    });
  }

  parts.push(...imageParts);
  return parts;
}

function buildStoppedAssistantContent(content: string) {
  const trimmed = content.trimEnd();
  return trimmed ? `${trimmed}\n\n[已暂停]` : "已暂停";
}

async function readAttachmentsWithMode(
  file: File,
  mode: DocumentParseMode,
): Promise<FileAttachment[]> {
  try {
    const extracted = await extractAttachments(file, mode);
    return extracted.map((attachment) => ({
      id: createId(),
      name: attachment.name,
      size: attachment.size,
      type: attachment.type,
      kind: attachment.kind,
      content: attachment.content,
      sourceFileName: attachment.sourceFileName,
      sourcePage: attachment.sourcePage,
      role: attachment.role,
      summary: attachment.summary,
    }));
  } catch (error) {
    const reason = error instanceof Error ? error.message : "未知错误";
    throw new Error(`"${file.name}" 解析失败: ${reason}`);
  }
}

function mergeHistory(current: ConversationHistoryItem[], loaded: ConversationHistoryItem[]) {
  const seen = new Set(current.map((item) => item.id));
  return [...current, ...loaded.filter((item) => !seen.has(item.id))].slice(0, HISTORY_LIMIT);
}

export default function App() {
  const [viewMode, setViewMode] = useState<ViewMode>("chat");
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [history, setHistory] = useState<ConversationHistoryItem[]>([]);
  const [historyLoaded, setHistoryLoaded] = useState(false);
  const [currentHistoryId, setCurrentHistoryId] = useState<string | null>(null);
  const [isDarkMode, setIsDarkMode] = useState(() => {
    try {
      const stored = window.localStorage.getItem(THEME_STORAGE_KEY);
      if (stored === "dark") {
        return true;
      }
      if (stored === "light") {
        return false;
      }
    } catch (error) {
      console.error("加载主题设置失败:", error);
    }

    return window.matchMedia?.("(prefers-color-scheme: dark)").matches ?? false;
  });
  const [settings, setSettings] = useState<AppSettings>(() => loadSettings());
  const [draftSettings, setDraftSettings] = useState<AppSettings>(() => loadSettings());
  const [documentParseMode, setDocumentParseMode] = useState<DocumentParseMode>(() => loadDocumentParseMode());
  const [reasoningEffort, setReasoningEffort] = useState<ReasoningEffort>(() => loadReasoningEffort());
  const [draft, setDraft] = useState("");
  const [attachments, setAttachments] = useState<FileAttachment[]>([]);
  const [pendingDocumentFiles, setPendingDocumentFiles] = useState<Array<{ id: string; file: File }>>(
    [],
  );
  const [isSending, setIsSending] = useState(false);
  const [isReadingAttachments, setIsReadingAttachments] = useState(false);
  const [pairwise, setPairwise] = useState<PairwiseComparison | null>(null);
  const [helpOpen, setHelpOpen] = useState(false);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [confirmRequest, setConfirmRequest] = useState<ConfirmRequest | null>(null);
  const [notification, setNotification] = useState<NotificationState | null>(null);
  const [isFullscreen, setIsFullscreen] = useState(Boolean(document.fullscreenElement));
  const notificationTimerRef = useRef<number | null>(null);
  const activeRequestControllerRef = useRef<AbortController | null>(null);
  const pairwiseRef = useRef<PairwiseComparison | null>(null);

  useEffect(() => {
    pairwiseRef.current = pairwise;
  }, [pairwise]);

  useEffect(() => {
    document.documentElement.classList.toggle("dark", isDarkMode);
    document.documentElement.setAttribute("data-theme", isDarkMode ? "dark" : "light");
    try {
      window.localStorage.setItem(THEME_STORAGE_KEY, isDarkMode ? "dark" : "light");
    } catch (error) {
      console.error("保存主题设置失败:", error);
    }
  }, [isDarkMode]);

  useEffect(() => {
    const onFullscreenChange = () => {
      setIsFullscreen(Boolean(document.fullscreenElement));
    };

    document.addEventListener("fullscreenchange", onFullscreenChange);
    return () => {
      document.removeEventListener("fullscreenchange", onFullscreenChange);
    };
  }, []);

  useEffect(() => {
    return () => {
      if (notificationTimerRef.current) {
        window.clearTimeout(notificationTimerRef.current);
      }
    };
  }, []);

  const showNotification = useCallback((text: string) => {
    setNotification({ id: Date.now(), text });
    if (notificationTimerRef.current) {
      window.clearTimeout(notificationTimerRef.current);
    }
    notificationTimerRef.current = window.setTimeout(() => {
      setNotification(null);
    }, NOTIFICATION_DURATION_MS);
  }, []);

  useEffect(() => {
    let cancelled = false;
    loadHistory().then((loaded) => {
      if (cancelled) {
        return;
      }
      setHistory((current) => (current.length > 0 ? mergeHistory(current, loaded) : loaded));
      setHistoryLoaded(true);
    });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (!historyLoaded) {
      return;
    }
    saveHistory(history).then((ok) => {
      if (!ok) {
        showNotification("历史记录保存失败，可能是附件内容过大");
      }
    });
  }, [history, historyLoaded, showNotification]);

  const canSend = useMemo(() => {
    return (
      !isSending &&
      !pairwise &&
      !isReadingAttachments &&
      (draft.trim().length > 0 || attachments.length > 0 || pendingDocumentFiles.length > 0)
    );
  }, [
    attachments.length,
    draft,
    isReadingAttachments,
    isSending,
    pairwise,
    pendingDocumentFiles.length,
  ]);
  const hasUserMessage = useMemo(() => {
    return messages.some((message) => message.role === "user");
  }, [messages]);
  const isEmptyConversation = viewMode === "chat" && !hasUserMessage;

  const persistConversation = (
    nextMessages: ChatMessage[],
    options?: { keepCurrentId?: boolean },
  ) => {
    if (!nextMessages.some((message) => message.role === "user")) {
      return;
    }

    const historyId = options?.keepCurrentId && currentHistoryId
      ? currentHistoryId
      : currentHistoryId ?? createId();

    const item: ConversationHistoryItem = {
      id: historyId,
      title: getConversationTitle(nextMessages),
      messages: nextMessages,
      timestamp: new Date().toISOString(),
    };

    setCurrentHistoryId(historyId);
    setHistory((prev) => [item, ...prev.filter((entry) => entry.id !== historyId)].slice(0, HISTORY_LIMIT));
  };

  const resetComposer = () => {
    setDraft("");
    setAttachments([]);
    setPendingDocumentFiles([]);
  };

  const openNewConversation = (prefill?: string) => {
    if (messages.length > 0 && viewMode === "chat") {
      persistConversation(messages, { keepCurrentId: true });
    }

    setViewMode("chat");
    setCurrentHistoryId(null);
    setMessages([]);
    setPairwise(null);
    setDraft(prefill ?? "");
    setAttachments([]);
    setPendingDocumentFiles([]);
  };

  const handleUseExample = (prompt: string) => {
    setViewMode("chat");
    setDraft(prompt);
  };

  const handleDocumentParseModeChange = (value: DocumentParseMode) => {
    setDocumentParseMode(value);
    if (!saveDocumentParseMode(value)) {
      showNotification("解析模式保存失败");
    }
  };

  const handleSelectFiles = async (fileList: FileList | null) => {
    if (!fileList || fileList.length === 0) {
      return;
    }

    const selectedFiles = Array.from(fileList);
    const pendingDocItems: Array<{ id: string; file: File }> = [];
    const filesToParseNow: File[] = [];

    for (const file of selectedFiles) {
      if (isLegacyPresentationFileName(file.name)) {
        showNotification(
          `"${file.name}"：暂不支持老式 ".ppt" 文件，请另存为 ".pptx" 后上传`,
        );
        continue;
      }
      if (isDocumentParseModeRelevantFileName(file.name)) {
        pendingDocItems.push({ id: createId(), file });
      } else {
        filesToParseNow.push(file);
      }
    }

    if (pendingDocItems.length > 0) {
      setPendingDocumentFiles((prev) => [...prev, ...pendingDocItems]);
      showNotification(
        pendingDocItems.length === 1
          ? `已添加文档「${pendingDocItems[0].file.name}」，发送时将按所选模式解析`
          : `已添加 ${pendingDocItems.length} 个文档，发送时将按所选模式解析`,
      );
    }

    if (filesToParseNow.length === 0) {
      return;
    }

    setIsReadingAttachments(true);

    try {
      const results = await Promise.allSettled(
        filesToParseNow.map((file) => readAttachmentsWithMode(file, documentParseMode)),
      );

      const nextAttachments = results
        .filter((result): result is PromiseFulfilledResult<FileAttachment[]> => result.status === "fulfilled")
        .flatMap((result) => result.value);

      const failedResults = results.filter(
        (result): result is PromiseRejectedResult => result.status === "rejected",
      );
      const failedCount = failedResults.length;
      const firstFailureMessage = failedResults[0]?.reason instanceof Error
        ? failedResults[0].reason.message
        : "附件解析失败";

      if (nextAttachments.length > 0) {
        setAttachments((prev) => [...prev, ...nextAttachments]);
      }

      if (failedCount > 0) {
        showNotification(
          failedCount === filesToParseNow.length
            ? firstFailureMessage
            : `已添加 ${nextAttachments.length} 个附件，另有 ${failedCount} 个解析失败：${firstFailureMessage}`,
        );
        return;
      }

      showNotification(`已添加 ${nextAttachments.length} 个附件`);
    } finally {
      setIsReadingAttachments(false);
    }
  };

  const handleLoadConversation = (id: string) => {
    const conversation = history.find((item) => item.id === id);
    if (!conversation) {
      return;
    }

    setViewMode("chat");
    setCurrentHistoryId(conversation.id);
    setMessages(conversation.messages);
    setPairwise(null);
    resetComposer();
  };

  const handleDeleteHistory = (id: string) => {
    const target = history.find((item) => item.id === id);
    setConfirmRequest({
      title: "删除对话",
      message: `确定要删除「${target?.title ?? "这条对话"}」吗？`,
      confirmLabel: "删除",
      onConfirm: () => {
        setHistory((prev) => prev.filter((item) => item.id !== id));
        if (currentHistoryId === id) {
          setCurrentHistoryId(null);
          setMessages([]);
          setViewMode("chat");
        }
      },
    });
  };

  const handleClearHistory = () => {
    setConfirmRequest({
      title: "清空历史记录",
      message: "确定要清空所有历史记录吗？此操作无法撤销。",
      confirmLabel: "全部清空",
      onConfirm: () => {
        setHistory([]);
        setCurrentHistoryId(null);
        setMessages([]);
        setViewMode("chat");
        showNotification("历史记录已清空");
      },
    });
  };

  const handleStop = () => {
    if (!isSending || !activeRequestControllerRef.current) {
      return;
    }

    activeRequestControllerRef.current.abort();
    showNotification("已暂停当前回复");
  };

  const finalizeChosenAssistant = (
    baseMessages: ChatMessage[],
    assistant: ChatMessage,
  ) => {
    const finalMessages = [...baseMessages, assistant];
    setPairwise(null);
    setMessages(finalMessages);
    persistConversation(finalMessages, { keepCurrentId: true });
  };

  const handleChoosePairwise = async (choice: "A" | "B") => {
    const current = pairwiseRef.current;
    if (!current || isSending) {
      return;
    }

    const chosen = choice === "A" ? current.optionA : current.optionB;
    const rejected = choice === "A" ? current.optionB : current.optionA;
    if (!chosen.content.trim() || !rejected.content.trim()) {
      showNotification("两边回复都生成后才能选择");
      return;
    }

    const elapsed = Math.round(performance.now() - current.startedAt);
    const chosenFinal: ChatMessage = {
      ...chosen,
      responseTimeMs: elapsed,
      reasoning: undefined,
    };

    finalizeChosenAssistant(current.baseMessages, chosenFinal);

    const sink = await submitPairwiseDpo(
      buildPairwiseDpoSample({
        prompt: current.promptMessages,
        chosenContent: chosen.content,
        rejectedContent: rejected.content,
        sessionId: currentHistoryId ?? current.id,
        model: settings.model,
      }),
    );
    if (sink === "server") {
      showNotification("已记录偏好样本（写入 Athlon 训练数据）");
    } else if (sink === "local") {
      showNotification("已记录偏好样本（本地缓存；从 Agent 打开且开启训练采集可同步落盘）");
    } else {
      showNotification("偏好样本保存失败");
    }
  };

  const handleSend = async () => {
    if (isSending || isReadingAttachments || pairwise) {
      return;
    }

    const trimmedDraft = draft.trim();
    const currentAttachments = attachments;
    const currentPending = pendingDocumentFiles;

    if (!trimmedDraft && currentAttachments.length === 0 && currentPending.length === 0) {
      return;
    }

    let mergedAttachments = [...currentAttachments];
    const hadPendingDocs = currentPending.length > 0;

    if (hadPendingDocs) {
      setIsReadingAttachments(true);
      try {
        const results = await Promise.allSettled(
          currentPending.map((item) => readAttachmentsWithMode(item.file, documentParseMode)),
        );

        const fulfilled = results
          .filter((result): result is PromiseFulfilledResult<FileAttachment[]> => result.status === "fulfilled")
          .flatMap((result) => result.value);

        const failed = results.filter(
          (result): result is PromiseRejectedResult => result.status === "rejected",
        );

        if (failed.length > 0) {
          const firstFailureMessage = failed[0].reason instanceof Error
            ? failed[0].reason.message
            : "附件解析失败";
          if (fulfilled.length === 0) {
            showNotification(firstFailureMessage);
            return;
          }
          showNotification(
            `已解析 ${fulfilled.length} 项内容，另有 ${failed.length} 个文档失败：${firstFailureMessage}`,
          );
        }

        mergedAttachments = [...currentAttachments, ...fulfilled];
        setPendingDocumentFiles([]);
      } finally {
        setIsReadingAttachments(false);
      }
    }

    if (!trimmedDraft && mergedAttachments.length === 0) {
      return;
    }

    const outgoingMessages: ChatMessage[] = [
      createMessage(
        "user",
        trimmedDraft,
        mergedAttachments,
        hadPendingDocs ? documentParseMode : undefined,
      ),
    ];

    const requestMessages = [...messages, ...outgoingMessages];
    const promptMessages = buildChatRequestMessages(requestMessages);
    const controller = new AbortController();
    activeRequestControllerRef.current = controller;

    const usePairwise =
      settings.pairwiseSampleRate > 0 && Math.random() < settings.pairwiseSampleRate;

    setViewMode("chat");
    resetComposer();
    setIsSending(true);

    const reasoningEffortSnapshot = reasoningEffort;
    const responseStartedAt = performance.now();

    if (usePairwise) {
      const temperatureA = settings.temperature;
      const temperatureB = pairwiseAlternateTemperature(settings.temperature);
      const optionA = createMessage("assistant", "");
      const optionB = createMessage("assistant", "");
      const comparison: PairwiseComparison = {
        id: createId(),
        promptMessages,
        optionA,
        optionB,
        baseMessages: requestMessages,
        startedAt: responseStartedAt,
        temperatureA,
        temperatureB,
      };
      setPairwise(comparison);
      // 对比模式下只保留到用户这句，双栏占主视觉（Gemini 布局）
      setMessages(requestMessages);
      pairwiseRef.current = comparison;

      let contentA = "";
      let contentB = "";
      let reasoningA = "";
      let reasoningB = "";
      let pendingFrame = 0;

      const flushPair = () => {
        pendingFrame = 0;
        setPairwise((prev) =>
          prev
            ? {
                ...prev,
                optionA: {
                  ...prev.optionA,
                  content: contentA,
                  reasoning: reasoningA || undefined,
                },
                optionB: {
                  ...prev.optionB,
                  content: contentB,
                  reasoning: reasoningB || undefined,
                },
              }
            : prev,
        );
      };
      const scheduleFlush = () => {
        if (!pendingFrame) {
          pendingFrame = window.requestAnimationFrame(flushPair);
        }
      };

      try {
        // 同一 messages：并行两路，仅 temperature 不同
        await Promise.all([
          streamChatCompletion(
            settings,
            promptMessages,
            {
              onChunk: (chunk) => {
                contentA += chunk;
                scheduleFlush();
              },
              onReasoningChunk: (chunk) => {
                reasoningA += chunk;
                scheduleFlush();
              },
            },
            controller.signal,
            reasoningEffortSnapshot,
            { temperature: temperatureA },
          ),
          streamChatCompletion(
            settings,
            promptMessages,
            {
              onChunk: (chunk) => {
                contentB += chunk;
                scheduleFlush();
              },
              onReasoningChunk: (chunk) => {
                reasoningB += chunk;
                scheduleFlush();
              },
            },
            controller.signal,
            reasoningEffortSnapshot,
            { temperature: temperatureB },
          ),
        ]);
        if (pendingFrame) {
          window.cancelAnimationFrame(pendingFrame);
          pendingFrame = 0;
        }
        flushPair();
      } catch (error) {
        if (pendingFrame) {
          window.cancelAnimationFrame(pendingFrame);
        }
        if (isAbortError(error)) {
          setPairwise(null);
          const stopped = createMessage("assistant", buildStoppedAssistantContent(contentA || contentB));
          finalizeChosenAssistant(requestMessages, stopped);
          return;
        }
        console.error("对比请求失败:", error);
        const errorText = error instanceof Error ? error.message : "未知错误";
        setPairwise(null);
        finalizeChosenAssistant(requestMessages, createMessage("assistant", `请求失败: ${errorText}`));
      } finally {
        if (activeRequestControllerRef.current === controller) {
          activeRequestControllerRef.current = null;
        }
        setIsSending(false);
      }
      return;
    }

    const assistantMessage = createMessage("assistant", "");
    setMessages([...requestMessages, assistantMessage]);

    let assistantContent = "";
    let assistantReasoning = "";
    let pendingFrame = 0;

    const flushStream = () => {
      pendingFrame = 0;
      setMessages((prev) =>
        prev.map((message) =>
          message.id === assistantMessage.id
            ? { ...message, content: assistantContent, reasoning: assistantReasoning || undefined }
            : message,
        ),
      );
    };
    const scheduleFlush = () => {
      if (!pendingFrame) {
        pendingFrame = window.requestAnimationFrame(flushStream);
      }
    };
    const finish = (content: string) => {
      if (pendingFrame) {
        window.cancelAnimationFrame(pendingFrame);
        pendingFrame = 0;
      }
      const finalMessages = requestMessages.concat({
        ...assistantMessage,
        content,
        reasoning: assistantReasoning.trim() ? assistantReasoning : undefined,
        responseTimeMs: Math.round(performance.now() - responseStartedAt),
      });
      setMessages(finalMessages);
      persistConversation(finalMessages, { keepCurrentId: true });
    };

    try {
      await streamChatCompletion(
        settings,
        promptMessages,
        {
          onChunk: (chunk) => {
            assistantContent += chunk;
            scheduleFlush();
          },
          onReasoningChunk: (chunk) => {
            assistantReasoning += chunk;
            scheduleFlush();
          },
        },
        controller.signal,
        reasoningEffortSnapshot,
      );
      finish(assistantContent);
    } catch (error) {
      if (isAbortError(error)) {
        finish(buildStoppedAssistantContent(assistantContent));
        return;
      }

      console.error("请求失败:", error);
      const errorText = error instanceof Error ? error.message : "未知错误";
      finish(`请求失败: ${errorText}`);
    } finally {
      if (activeRequestControllerRef.current === controller) {
        activeRequestControllerRef.current = null;
      }
      setIsSending(false);
    }
  };

  const handleToggleFullscreen = async () => {
    if (document.fullscreenElement) {
      await document.exitFullscreen();
      return;
    }

    await document.documentElement.requestFullscreen();
  };

  const handleOpenSettings = () => {
    setDraftSettings(settings);
    setSettingsOpen(true);
  };

  const handleSaveSettings = () => {
    const rate = Number(draftSettings.pairwiseSampleRate);
    const normalized: AppSettings = {
      apiUrl: draftSettings.apiUrl.trim() || DEFAULT_SETTINGS.apiUrl,
      apiKey: draftSettings.apiKey.trim(),
      model: draftSettings.model.trim() || DEFAULT_SETTINGS.model,
      temperature: Number.isFinite(draftSettings.temperature)
        ? draftSettings.temperature
        : DEFAULT_SETTINGS.temperature,
      maxTokens: Number.isFinite(draftSettings.maxTokens)
        ? draftSettings.maxTokens
        : DEFAULT_SETTINGS.maxTokens,
      pairwiseSampleRate: Number.isFinite(rate)
        ? Math.min(1, Math.max(0, rate))
        : DEFAULT_SETTINGS.pairwiseSampleRate,
    };

    setSettings(normalized);
    if (!saveSettings(normalized)) {
      showNotification("设置保存失败");
      return;
    }
    setSettingsOpen(false);
    showNotification("设置已保存");
  };

  const handleResetSettings = () => {
    setDraftSettings(DEFAULT_SETTINGS);
    setSettings(DEFAULT_SETTINGS);
    clearSettingsStorage();
    showNotification("已恢复默认设置");
  };

  const composerProps = {
    draft,
    attachments,
    pendingDocuments: pendingDocumentFiles,
    documentParseMode,
    isSending,
    isReadingAttachments,
    disabled: !canSend,
    onDraftChange: setDraft,
    onDocumentParseModeChange: handleDocumentParseModeChange,
    onSend: handleSend,
    onStop: handleStop,
    onSelectFiles: handleSelectFiles,
    onRemoveFile: (id: string) => {
      setAttachments((prev) => prev.filter((file) => file.id !== id));
    },
    onRemovePendingDocument: (id: string) => {
      setPendingDocumentFiles((prev) => prev.filter((item) => item.id !== id));
    },
    reasoningEffort,
    onReasoningEffortChange: (value: ReasoningEffort) => {
      setReasoningEffort(value);
      saveReasoningEffort(value);
    },
  };

  const hasApiKey = Boolean(settings.apiKey.trim());
  const modelLabel = hasApiKey || !isAgentHostedPage() ? settings.model : "Athlon Agent";
  const apiStatus = hasApiKey ? "API 已配置" : isAgentHostedPage() ? "使用 Agent 模型" : "未配置 API Key";
  const apiReady = hasApiKey || isAgentHostedPage();

  return (
    <div className="flex h-screen flex-col bg-app text-fg">
      <AppHeader
        isFullscreen={isFullscreen}
        isDarkMode={isDarkMode}
        onToggleTheme={() => setIsDarkMode((prev) => !prev)}
        onToggleFullscreen={handleToggleFullscreen}
      />

      <div className="flex min-h-0 flex-1">
        <Sidebar
          viewMode={viewMode}
          history={history}
          currentHistoryId={currentHistoryId}
          onNewConversation={() => openNewConversation()}
          onOpenSettings={handleOpenSettings}
          onOpenHelp={() => setHelpOpen(true)}
          onClearHistory={handleClearHistory}
          onLoadConversation={handleLoadConversation}
          onDeleteHistory={handleDeleteHistory}
        />

        <main className="flex min-h-0 flex-1 flex-col overflow-hidden">
          {viewMode === "vllm" ? (
            <Suspense
              fallback={
                <div className="flex flex-1 items-center justify-center text-fg-muted">
                  <Loader2 className="animate-spin" size={20} />
                </div>
              }
            >
              <VllmMetricsDashboard apiUrl={settings.apiUrl} apiKey={settings.apiKey} />
            </Suspense>
          ) : isEmptyConversation ? (
            <EmptyConversation {...composerProps} onUseExample={handleUseExample} />
          ) : (
            <>
              {pairwise ? (
                <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
                  <div className="mx-auto w-full max-w-3xl shrink-0 px-6 pt-4">
                    <ChatPane
                      messages={messages.slice(-1)}
                      isSending={false}
                      onCopyNotice={showNotification}
                    />
                  </div>
                  <PairwiseCompare
                    optionA={pairwise.optionA}
                    optionB={pairwise.optionB}
                    isStreaming={isSending}
                    temperatureA={pairwise.temperatureA}
                    temperatureB={pairwise.temperatureB}
                    onChoose={handleChoosePairwise}
                    onCopyNotice={showNotification}
                  />
                </div>
              ) : (
                <ChatPane
                  messages={messages}
                  isSending={isSending}
                  onCopyNotice={showNotification}
                />
              )}
              <div className="shrink-0 px-6 pb-3 pt-1">
                <Composer {...composerProps} />
                <div className="mx-auto mt-2 flex max-w-3xl items-center justify-center gap-1.5 text-[11px] text-fg-subtle">
                  <span
                    className={["h-1.5 w-1.5 rounded-full", apiReady ? "bg-emerald-500" : "bg-amber-500"].join(" ")}
                    aria-hidden
                  />
                  <span>{modelLabel}</span>
                  <span aria-hidden>·</span>
                  <span>{apiStatus}</span>
                  <span aria-hidden>·</span>
                  <span>AI 生成内容仅供参考</span>
                </div>
              </div>
            </>
          )}
        </main>
      </div>

      <Modal
        open={helpOpen}
        title="帮助文档"
        onClose={() => setHelpOpen(false)}
        footer={
          <button type="button" className={PRIMARY_BUTTON_CLASS} onClick={() => setHelpOpen(false)}>
            知道了
          </button>
        }
      >
        <div className="space-y-4 [&_strong]:text-fg">
          <section>
            <p><strong>开始对话</strong></p>
            <p>在居中输入框中输入第一条消息；发送后输入框会固定到底部。按 Enter 发送，Shift + Enter 换行。</p>
          </section>
          <section>
            <p><strong>文件上传</strong></p>
            <p>支持拖拽或点击选择代码、文本与 YAML（.yml / .yaml）、图片、PDF、Word、Excel/CSV 和 PPTX 文件。上传文档后会出现“纯文本”“智能补图”“全部页图”三档策略（图片等非文档附件仍会立即解析预览）；点击发送时才会按当前所选模式解析文档并一并发出。纯文本只提正文，智能补图会补充关键图片，全部页图更适合扫描件或图片主导文档；老式 PPT 文件会提示先转换为 PPTX。</p>
          </section>
          <section>
            <p><strong>推理强度</strong></p>
            <p>输入区可调节 Off / Low / High / Max。选择会写入请求的 thinking / enable_thinking / reasoning_effort（按当前模型映射）。开启推理且模型支持时，回复上方会出现可折叠的「思维链」区域展示流式 reasoning；回复结束后默认收起，可点击再次展开。</p>
          </section>
          <section>
            <p><strong>双回答对比（偏好采集）</strong></p>
            <p>
              设置里可配置采样率。命中后会并排生成选项 A/B，点「此回答更实用」即留下完整 DPO 对；后续对话只保留你选中的那条。桌面主 Chat 不再使用赞踩。
            </p>
          </section>
          <section>
            <p><strong>历史记录</strong></p>
            <p>每段包含用户消息的会话都会自动保存到浏览器本地（最多 {HISTORY_LIMIT} 条），你可以在左侧继续查看、加载或删除。</p>
          </section>
          <section>
            <p><strong>复制</strong></p>
            <p>代码块右上角可一键复制；鼠标悬停在回复上时，下方会出现复制整条回复的按钮。</p>
          </section>
        </div>
      </Modal>

      <Modal
        open={settingsOpen}
        title="设置"
        onClose={() => setSettingsOpen(false)}
        footer={
          <>
            <button type="button" className={`${SECONDARY_BUTTON_CLASS} mr-auto`} onClick={handleResetSettings}>
              重置默认
            </button>
            <button type="button" className={SECONDARY_BUTTON_CLASS} onClick={() => setSettingsOpen(false)}>
              取消
            </button>
            <button type="button" className={PRIMARY_BUTTON_CLASS} onClick={handleSaveSettings}>
              保存设置
            </button>
          </>
        }
      >
        <div className="space-y-4">
          <label className="block">
            <span className={LABEL_CLASS}>API 地址</span>
            <input
              type="text"
              className={INPUT_CLASS}
              value={draftSettings.apiUrl}
              onChange={(event) =>
                setDraftSettings((prev) => ({ ...prev, apiUrl: event.target.value }))
              }
            />
          </label>

          <label className="block">
            <span className={LABEL_CLASS}>API Key</span>
            <input
              type="password"
              placeholder="留空则使用 Athlon Agent 的模型"
              className={INPUT_CLASS}
              value={draftSettings.apiKey}
              onChange={(event) =>
                setDraftSettings((prev) => ({ ...prev, apiKey: event.target.value }))
              }
            />
            <p className="mt-1.5 text-xs text-fg-subtle">
              填写后会以 Bearer 方式发到上面的 API 地址。留空时，从 Athlon Agent 打开的页面会使用 Agent 已配置的模型，不再单独填写密钥。
            </p>
          </label>

          <label className="block">
            <span className={LABEL_CLASS}>模型名称</span>
            <input
              type="text"
              className={INPUT_CLASS}
              value={draftSettings.model}
              onChange={(event) =>
                setDraftSettings((prev) => ({ ...prev, model: event.target.value }))
              }
            />
          </label>

          <div className="grid gap-4 md:grid-cols-2">
            <label className="block">
              <span className={LABEL_CLASS}>Temperature</span>
              <input
                type="number"
                min={0}
                max={1}
                step={0.1}
                className={INPUT_CLASS}
                value={draftSettings.temperature}
                onChange={(event) =>
                  setDraftSettings((prev) => ({
                    ...prev,
                    temperature: Number(event.target.value),
                  }))
                }
              />
            </label>

            <label className="block">
              <span className={LABEL_CLASS}>Max Tokens</span>
              <input
                type="number"
                className={INPUT_CLASS}
                value={draftSettings.maxTokens}
                onChange={(event) =>
                  setDraftSettings((prev) => ({
                    ...prev,
                    maxTokens: Number(event.target.value),
                  }))
                }
              />
            </label>
          </div>

          <label className="block">
            <span className={LABEL_CLASS}>双回答对比采样率（0~1）</span>
            <input
              type="number"
              min={0}
              max={1}
              step={0.05}
              className={INPUT_CLASS}
              value={draftSettings.pairwiseSampleRate}
              onChange={(event) =>
                setDraftSettings((prev) => ({
                  ...prev,
                  pairwiseSampleRate: Number(event.target.value),
                }))
              }
            />
            <p className="mt-1.5 text-xs text-fg-subtle">
              默认 10%：对同一 messages 并行生成 A/B（B 使用更高 temperature），布局类似 Gemini。选「此回答更实用」写入完整
              DPO。0 关闭；从 Agent 打开且开启训练采集时写入 ~/.athlon-agent/training-data/。
            </p>
          </label>
        </div>
      </Modal>

      <Modal
        open={confirmRequest !== null}
        size="sm"
        title={confirmRequest?.title ?? ""}
        onClose={() => setConfirmRequest(null)}
        footer={
          <>
            <button type="button" className={SECONDARY_BUTTON_CLASS} onClick={() => setConfirmRequest(null)}>
              取消
            </button>
            <button
              type="button"
              className={DANGER_BUTTON_CLASS}
              autoFocus
              onClick={() => {
                confirmRequest?.onConfirm();
                setConfirmRequest(null);
              }}
            >
              {confirmRequest?.confirmLabel}
            </button>
          </>
        }
      >
        <p>{confirmRequest?.message}</p>
      </Modal>

      {notification ? (
        <div
          key={notification.id}
          role="status"
          className="pointer-events-none fixed left-1/2 top-4 z-[80] max-w-[min(90vw,480px)] -translate-x-1/2 animate-toast-in rounded-xl bg-zinc-900/95 px-4 py-2.5 text-sm text-white shadow-xl ring-1 ring-white/10 dark:bg-zinc-100 dark:text-zinc-900"
        >
          {notification.text}
        </div>
      ) : null}
    </div>
  );
}
