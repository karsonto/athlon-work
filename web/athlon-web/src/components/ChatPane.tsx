import { memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { ArrowDown, Check, ChevronRight, Copy, FileImage, FileText, X } from "lucide-react";
import type { ChatMessage, FileAttachment } from "../types";
import { AthlonIcon } from "./AthlonIcon";
import { copyTextToClipboard, MarkdownContent } from "./MarkdownContent";

const STICK_TO_BOTTOM_THRESHOLD = 96;

interface ChatPaneProps {
  messages: ChatMessage[];
  isSending: boolean;
  onCopyNotice: (message: string) => void;
}

function buildPreviewDocument(rawHtml: string) {
  if (/<html[\s>]|<!doctype/i.test(rawHtml)) {
    return rawHtml;
  }

  return `<!doctype html>
<html lang="zh-CN">
  <head>
    <meta charset="UTF-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>HTML 预览</title>
    <style>
      body {
        margin: 0;
        min-height: 100vh;
        background: #ffffff;
      }
    </style>
  </head>
  <body>
${rawHtml}
  </body>
</html>`;
}

function formatResponseDuration(ms: number): string {
  if (!Number.isFinite(ms) || ms < 0) {
    return "—";
  }
  if (ms < 1000) {
    return `${Math.max(0, Math.round(ms))} ms`;
  }
  const seconds = ms / 1000;
  if (seconds < 60) {
    return `${seconds.toFixed(1)} 秒`;
  }
  const minutes = Math.floor(seconds / 60);
  const rest = Math.round(seconds % 60);
  return `${minutes} 分 ${rest} 秒`;
}

function getAttachmentLabel(attachment: FileAttachment) {
  return attachment.summary ?? (attachment.kind === "image" ? "图片附件" : "已附带文件内容");
}

function summarizeAttachmentGroups(attachments: FileAttachment[]) {
  const textCount = attachments.filter((attachment) => attachment.kind === "text").length;
  const imageCount = attachments.filter((attachment) => attachment.kind === "image").length;

  const labels: string[] = [];
  if (textCount > 0) {
    labels.push("正文已提取");
  }
  if (imageCount > 0) {
    const hasEmbeddedImages = attachments.some((attachment) => attachment.role === "embedded_image");
    labels.push(hasEmbeddedImages ? `补充图片 ${imageCount} 张` : `页面图片 ${imageCount} 张`);
  }
  return labels;
}

function TypingIndicator() {
  return (
    <div className="flex h-7 items-center gap-1.5" aria-label="正在生成回复">
      {[0, 150, 300].map((delay) => (
        <span
          key={delay}
          className="h-1.5 w-1.5 animate-typing rounded-full bg-fg-subtle"
          style={{ animationDelay: `${delay}ms` }}
        />
      ))}
    </div>
  );
}

function AssistantReasoningBlock({ reasoning, isLive }: { reasoning: string; isLive: boolean }) {
  const wasLiveRef = useRef(false);
  const [open, setOpen] = useState(isLive);

  useEffect(() => {
    if (isLive) {
      setOpen(true);
    } else if (wasLiveRef.current) {
      setOpen(false);
    }
    wasLiveRef.current = isLive;
  }, [isLive]);

  return (
    <div className="mb-3 overflow-hidden rounded-xl border border-line bg-surface-2/60">
      <button
        type="button"
        onClick={() => setOpen((value) => !value)}
        className="flex w-full items-center gap-2 px-3 py-2 text-left text-xs font-medium text-fg-muted transition hover:text-fg"
      >
        <ChevronRight
          className={["h-3.5 w-3.5 shrink-0 transition-transform", open ? "rotate-90" : ""].join(" ")}
          aria-hidden
        />
        {isLive ? "思考中" : "思维链"}
        {isLive ? (
          <span className="ml-1 inline-flex gap-0.5">
            {[0, 150, 300].map((delay) => (
              <span
                key={delay}
                className="h-1 w-1 animate-typing rounded-full bg-violet-400"
                style={{ animationDelay: `${delay}ms` }}
              />
            ))}
          </span>
        ) : null}
      </button>
      {open ? (
        <div className="max-h-72 overflow-y-auto border-l-2 border-violet-300/60 mx-3 mb-3 pl-3 whitespace-pre-wrap break-words text-xs leading-relaxed text-fg-muted dark:border-violet-500/40">
          {reasoning}
        </div>
      ) : null}
    </div>
  );
}

function CopyMessageButton({ content, onCopyNotice }: { content: string; onCopyNotice: (message: string) => void }) {
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    if (!copied) {
      return;
    }
    const timeoutId = window.setTimeout(() => setCopied(false), 1600);
    return () => window.clearTimeout(timeoutId);
  }, [copied]);

  return (
    <button
      type="button"
      className="inline-flex items-center gap-1 rounded-md px-1.5 py-1 transition hover:bg-surface-2 hover:text-fg"
      onClick={() => {
        copyTextToClipboard(content)
          .then(() => {
            setCopied(true);
            onCopyNotice("回复已复制到剪贴板");
          })
          .catch(() => onCopyNotice("复制失败，请手动选择内容"));
      }}
      aria-label="复制回复"
      title="复制回复"
    >
      {copied ? <Check size={13} className="text-emerald-500" /> : <Copy size={13} />}
    </button>
  );
}

interface MessageItemProps {
  message: ChatMessage;
  isStreaming: boolean;
  onCopyNotice: (message: string) => void;
  onPreviewHtml: (html: string) => void;
  onPreviewImage: (attachment: FileAttachment) => void;
}

const UserMessage = memo(function UserMessage({
  message,
  onPreviewImage,
}: Pick<MessageItemProps, "message" | "onPreviewImage">) {
  const imageAttachments = message.attachments?.filter((attachment) => attachment.kind === "image") ?? [];
  const textAttachments = message.attachments?.filter((attachment) => attachment.kind === "text") ?? [];
  const hasBody = message.content.trim().length > 0;

  return (
    <div className="flex animate-fade-in flex-col items-end gap-2">
      {imageAttachments.length > 0 ? (
        <div className="flex max-w-[85%] flex-wrap justify-end gap-2">
          {imageAttachments.map((attachment) => (
            <button
              key={attachment.id}
              type="button"
              className="group relative h-28 w-28 cursor-zoom-in overflow-hidden rounded-xl border border-line bg-surface-2"
              onClick={() => onPreviewImage(attachment)}
              aria-label={`查看图片 ${attachment.name}`}
              title={`${attachment.sourceFileName ?? attachment.name} · ${getAttachmentLabel(attachment)}`}
            >
              <img
                src={attachment.content}
                alt={attachment.name}
                className="h-full w-full object-cover transition duration-200 group-hover:scale-105"
              />
            </button>
          ))}
        </div>
      ) : null}

      {textAttachments.length > 0 ? (
        <div className="flex max-w-[85%] flex-wrap justify-end gap-2">
          {textAttachments.map((attachment) => (
            <div
              key={attachment.id}
              className="inline-flex items-center gap-2 rounded-xl border border-line bg-surface px-3 py-2 text-xs text-fg-muted"
            >
              <FileText size={14} className="shrink-0 text-brand" />
              <span className="max-w-56 truncate font-medium text-fg">
                {attachment.sourceFileName ?? attachment.name}
              </span>
              <span className="text-fg-subtle">{getAttachmentLabel(attachment)}</span>
            </div>
          ))}
        </div>
      ) : null}

      {hasBody ? (
        <div className="max-w-[85%] whitespace-pre-wrap break-words rounded-2xl rounded-br-md bg-brand px-4 py-2.5 text-[15px] leading-7 text-white shadow-sm">
          {message.content}
        </div>
      ) : message.attachments?.length ? (
        <div className="flex items-center gap-1.5 text-xs text-fg-subtle">
          <FileImage size={12} />
          {summarizeAttachmentGroups(message.attachments).join("，") || `已上传 ${message.attachments.length} 个附件`}
        </div>
      ) : null}
    </div>
  );
});

const AssistantMessage = memo(function AssistantMessage({
  message,
  isStreaming,
  onCopyNotice,
  onPreviewHtml,
}: Omit<MessageItemProps, "onPreviewImage">) {
  const hasReasoning = Boolean(message.reasoning?.trim());
  const showTyping = isStreaming && !message.content && !hasReasoning;

  return (
    <div className="group flex animate-fade-in gap-3">
      <AthlonIcon className="mt-0.5 h-7 w-7 shrink-0 rounded-lg" alt="" />
      <div className="min-w-0 flex-1">
        {hasReasoning ? <AssistantReasoningBlock reasoning={message.reasoning!} isLive={isStreaming} /> : null}
        {showTyping ? (
          <TypingIndicator />
        ) : message.content ? (
          <MarkdownContent content={message.content} onCopy={onCopyNotice} onPreviewHtml={onPreviewHtml} />
        ) : null}
        {!isStreaming && message.content ? (
          <div className="mt-2 flex items-center gap-2 text-xs tabular-nums text-fg-subtle opacity-0 transition group-hover:opacity-100 focus-within:opacity-100">
            <CopyMessageButton content={message.content} onCopyNotice={onCopyNotice} />
            {message.responseTimeMs != null ? (
              <span>耗时 {formatResponseDuration(message.responseTimeMs)}</span>
            ) : null}
          </div>
        ) : null}
      </div>
    </div>
  );
});

function PreviewOverlay({
  title,
  subtitle,
  onClose,
  children,
  fullHeight,
}: {
  title: string;
  subtitle: string;
  onClose: () => void;
  children: ReactNode;
  fullHeight?: boolean;
}) {
  return (
    <div
      className="fixed inset-0 z-[70] flex animate-fade-in items-center justify-center bg-black/70 p-4 backdrop-blur-sm"
      onClick={onClose}
    >
      <div
        className={[
          "flex max-h-full w-full max-w-[min(96vw,1400px)] flex-col overflow-hidden rounded-2xl border border-white/10 bg-zinc-900 shadow-2xl",
          fullHeight ? "h-[88vh]" : "",
        ].join(" ")}
        onClick={(event) => event.stopPropagation()}
      >
        <div className="flex items-center justify-between gap-3 border-b border-white/10 px-4 py-3 text-sm text-zinc-200">
          <div className="min-w-0">
            <div className="truncate font-medium">{title}</div>
            <div className="text-xs text-zinc-400">{subtitle}</div>
          </div>
          <button
            type="button"
            className="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-lg text-zinc-400 transition hover:bg-white/10 hover:text-white"
            onClick={onClose}
            aria-label="关闭预览"
          >
            <X size={18} />
          </button>
        </div>
        {children}
      </div>
    </div>
  );
}

export function ChatPane({ messages, isSending, onCopyNotice }: ChatPaneProps) {
  const [previewImage, setPreviewImage] = useState<FileAttachment | null>(null);
  const [previewHtml, setPreviewHtml] = useState<string | null>(null);
  const [isAtBottom, setIsAtBottom] = useState(true);
  const viewportRef = useRef<HTMLDivElement | null>(null);
  const stickToBottomRef = useRef(true);
  const lastMessageCountRef = useRef(0);
  const firstMessageIdRef = useRef<string | undefined>(undefined);

  const lastAssistantId = useMemo(() => {
    for (let i = messages.length - 1; i >= 0; i -= 1) {
      if (messages[i].role === "assistant") {
        return messages[i].id;
      }
    }
    return null;
  }, [messages]);

  const scrollToBottom = useCallback((behavior: ScrollBehavior = "auto") => {
    const viewport = viewportRef.current;
    if (viewport) {
      viewport.scrollTo({ top: viewport.scrollHeight, behavior });
    }
  }, []);

  useLayoutEffect(() => {
    const firstId = messages[0]?.id;
    const conversationChanged = firstId !== firstMessageIdRef.current;
    const messageAdded = messages.length > lastMessageCountRef.current;
    firstMessageIdRef.current = firstId;
    lastMessageCountRef.current = messages.length;

    if (conversationChanged || messageAdded) {
      stickToBottomRef.current = true;
      setIsAtBottom(true);
    }
    if (stickToBottomRef.current) {
      scrollToBottom();
    }
  }, [messages, scrollToBottom]);

  const handleScroll = () => {
    const viewport = viewportRef.current;
    if (!viewport) {
      return;
    }
    const distance = viewport.scrollHeight - viewport.scrollTop - viewport.clientHeight;
    const atBottom = distance < STICK_TO_BOTTOM_THRESHOLD;
    stickToBottomRef.current = atBottom;
    setIsAtBottom(atBottom);
  };

  useEffect(() => {
    if (!previewImage && !previewHtml) {
      return;
    }

    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setPreviewImage(null);
        setPreviewHtml(null);
      }
    };

    window.addEventListener("keydown", onKeyDown);
    return () => {
      window.removeEventListener("keydown", onKeyDown);
    };
  }, [previewHtml, previewImage]);

  return (
    <div className="relative flex min-h-0 w-full flex-1 flex-col">
      <div ref={viewportRef} onScroll={handleScroll} className="min-h-0 flex-1 overflow-y-auto">
        <div className="mx-auto flex w-full max-w-3xl flex-col gap-8 px-6 pb-10 pt-8">
          {messages.map((message) =>
            message.role === "user" ? (
              <UserMessage key={message.id} message={message} onPreviewImage={setPreviewImage} />
            ) : (
              <AssistantMessage
                key={message.id}
                message={message}
                isStreaming={isSending && message.id === lastAssistantId}
                onCopyNotice={onCopyNotice}
                onPreviewHtml={setPreviewHtml}
              />
            ),
          )}
        </div>
      </div>

      {!isAtBottom ? (
        <button
          type="button"
          className="absolute bottom-4 left-1/2 inline-flex h-9 w-9 -translate-x-1/2 animate-fade-in items-center justify-center rounded-full border border-line bg-surface text-fg-muted shadow-lg transition hover:text-fg"
          onClick={() => {
            stickToBottomRef.current = true;
            scrollToBottom("smooth");
          }}
          aria-label="回到底部"
          title="回到底部"
        >
          <ArrowDown size={16} />
        </button>
      ) : null}

      {previewImage ? (
        <PreviewOverlay
          title={previewImage.name}
          subtitle={`${(previewImage.size / 1024).toFixed(2)} KB`}
          onClose={() => setPreviewImage(null)}
        >
          <div className="flex items-center justify-center overflow-auto p-4">
            <img
              src={previewImage.content}
              alt={previewImage.name}
              className="h-auto max-h-[82vh] w-auto max-w-full rounded-xl object-contain"
            />
          </div>
        </PreviewOverlay>
      ) : null}

      {previewHtml ? (
        <PreviewOverlay
          title="HTML 预览"
          subtitle="已在沙箱环境中渲染，不会影响当前页面"
          onClose={() => setPreviewHtml(null)}
          fullHeight
        >
          <div className="flex-1 overflow-hidden bg-white">
            <iframe
              title="HTML 预览"
              srcDoc={buildPreviewDocument(previewHtml)}
              sandbox="allow-scripts"
              className="h-full w-full border-0 bg-white"
            />
          </div>
        </PreviewOverlay>
      ) : null}
    </div>
  );
}
