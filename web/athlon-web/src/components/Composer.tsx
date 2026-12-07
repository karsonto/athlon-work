import { useLayoutEffect, useRef, useState } from "react";
import { ArrowUp, Atom, FileImage, FileText, Loader2, Paperclip, Upload, X } from "lucide-react";
import { ACCEPTED_FILE_TYPES } from "../lib/config";
import type { DocumentParseMode, FileAttachment } from "../types";

const TEXTAREA_MIN_HEIGHT = 28;
const TEXTAREA_MAX_HEIGHT = 240;

export interface PendingDocumentItem {
  id: string;
  file: File;
}

interface ComposerProps {
  draft: string;
  attachments: FileAttachment[];
  pendingDocuments: PendingDocumentItem[];
  documentParseMode: DocumentParseMode;
  isSending?: boolean;
  isReadingAttachments?: boolean;
  disabled?: boolean;
  autoFocus?: boolean;
  onDraftChange: (value: string) => void;
  onDocumentParseModeChange: (value: DocumentParseMode) => void;
  onSend: () => void;
  onStop: () => void;
  onSelectFiles: (files: FileList | null) => void;
  onRemoveFile: (id: string) => void;
  onRemovePendingDocument: (id: string) => void;
  deepThinkEnabled: boolean;
  onDeepThinkChange: (value: boolean) => void;
}

const DOCUMENT_PARSE_MODE_OPTIONS: Array<{
  value: DocumentParseMode;
  label: string;
  hint: string;
}> = [
  {
    value: "text_only",
    label: "纯文本",
    hint: "只提取正文，速度最快",
  },
  {
    value: "smart_visual",
    label: "智能补图",
    hint: "正文 + 少量关键图片，默认推荐",
  },
  {
    value: "all_visual",
    label: "全部页图",
    hint: "适合扫描件；PDF 最多附 12 页图，DOCX 为全部内嵌图",
  },
];

function formatFileSize(bytes: number) {
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

export function Composer({
  draft,
  attachments,
  pendingDocuments,
  documentParseMode,
  isSending,
  isReadingAttachments,
  disabled,
  autoFocus,
  onDraftChange,
  onDocumentParseModeChange,
  onSend,
  onStop,
  onSelectFiles,
  onRemoveFile,
  onRemovePendingDocument,
  deepThinkEnabled,
  onDeepThinkChange,
}: ComposerProps) {
  const textareaRef = useRef<HTMLTextAreaElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const dragDepthRef = useRef(0);
  const [isDragging, setIsDragging] = useState(false);
  const showDocumentParseMode = pendingDocuments.length > 0;
  const activeParseHint = DOCUMENT_PARSE_MODE_OPTIONS.find((option) => option.value === documentParseMode)?.hint;

  useLayoutEffect(() => {
    const textarea = textareaRef.current;
    if (!textarea) {
      return;
    }
    textarea.style.height = "auto";
    const nextHeight = Math.min(Math.max(textarea.scrollHeight, TEXTAREA_MIN_HEIGHT), TEXTAREA_MAX_HEIGHT);
    textarea.style.height = `${nextHeight}px`;
    textarea.style.overflowY = textarea.scrollHeight > TEXTAREA_MAX_HEIGHT ? "auto" : "hidden";
  }, [draft]);

  return (
    <div className="mx-auto w-full max-w-3xl">
      <div
        className={[
          "relative rounded-3xl border bg-surface-raised p-3 shadow-[0_8px_30px_rgba(15,23,42,0.06)] transition dark:shadow-none",
          isDragging
            ? "border-brand ring-4 ring-brand/15"
            : "border-line focus-within:border-brand/50 focus-within:ring-4 focus-within:ring-brand/10",
        ].join(" ")}
        onDragEnter={(event) => {
          event.preventDefault();
          dragDepthRef.current += 1;
          setIsDragging(true);
        }}
        onDragOver={(event) => {
          event.preventDefault();
        }}
        onDragLeave={() => {
          dragDepthRef.current = Math.max(0, dragDepthRef.current - 1);
          if (dragDepthRef.current === 0) {
            setIsDragging(false);
          }
        }}
        onDrop={(event) => {
          event.preventDefault();
          dragDepthRef.current = 0;
          setIsDragging(false);
          onSelectFiles(event.dataTransfer.files);
        }}
      >
        {isDragging ? (
          <div className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center gap-2 rounded-3xl bg-brand-soft text-sm font-medium text-brand-fg backdrop-blur-[1px]">
            <Upload size={16} />
            松开即可添加附件
          </div>
        ) : null}

        <input
          ref={fileInputRef}
          type="file"
          multiple
          accept={ACCEPTED_FILE_TYPES}
          className="hidden"
          onChange={(event) => {
            onSelectFiles(event.target.files);
            event.currentTarget.value = "";
          }}
        />

        {pendingDocuments.length > 0 || attachments.length > 0 || isReadingAttachments ? (
          <div className="mb-2 flex flex-wrap gap-2 px-1">
            {pendingDocuments.map((item) => (
              <div
                key={item.id}
                className="group inline-flex items-center gap-2 rounded-xl border border-amber-200/80 bg-amber-50/80 py-1.5 pl-2.5 pr-1.5 text-xs text-amber-950 dark:border-amber-400/25 dark:bg-amber-500/10 dark:text-amber-100"
                title="发送时按所选模式解析"
              >
                <FileText size={14} className="shrink-0 text-amber-600 dark:text-amber-300" />
                <span className="max-w-44 truncate font-medium">{item.file.name}</span>
                <span className="text-[11px] text-amber-800/70 dark:text-amber-200/60">
                  {formatFileSize(item.file.size)} · 待解析
                </span>
                <button
                  type="button"
                  className="rounded-md p-0.5 text-amber-700/60 transition hover:bg-amber-100 hover:text-rose-600 dark:text-amber-300/70 dark:hover:bg-amber-500/20 dark:hover:text-rose-400"
                  onClick={() => onRemovePendingDocument(item.id)}
                  aria-label={`移除 ${item.file.name}`}
                >
                  <X size={13} />
                </button>
              </div>
            ))}
            {attachments.map((file) => (
              <div
                key={file.id}
                className="inline-flex items-center gap-2 rounded-xl border border-line bg-surface-2 py-1.5 pl-2.5 pr-1.5 text-xs text-fg-muted"
              >
                {file.kind === "image" ? (
                  <FileImage size={14} className="shrink-0 text-brand" />
                ) : (
                  <FileText size={14} className="shrink-0 text-brand" />
                )}
                <span className="max-w-44 truncate font-medium text-fg">{file.sourceFileName ?? file.name}</span>
                <button
                  type="button"
                  className="rounded-md p-0.5 text-fg-subtle transition hover:bg-surface hover:text-rose-600"
                  onClick={() => onRemoveFile(file.id)}
                  aria-label={`移除 ${file.name}`}
                >
                  <X size={13} />
                </button>
              </div>
            ))}
            {isReadingAttachments ? (
              <div className="inline-flex items-center gap-1.5 rounded-xl px-2 py-1.5 text-xs text-fg-muted">
                <Loader2 size={13} className="animate-spin" />
                正在解析附件…
              </div>
            ) : null}
          </div>
        ) : null}

        <textarea
          ref={textareaRef}
          rows={1}
          autoFocus={autoFocus}
          value={draft}
          onChange={(event) => {
            onDraftChange(event.target.value);
          }}
          onKeyDown={(event) => {
            if (event.key !== "Enter" || event.shiftKey || event.nativeEvent.isComposing || event.keyCode === 229) {
              return;
            }
            event.preventDefault();
            if (!disabled) {
              onSend();
            }
          }}
          placeholder="给 Athlon 发消息，Enter 发送，Shift + Enter 换行"
          className="block w-full resize-none bg-transparent px-2 py-1 text-[15px] leading-7 text-fg outline-none placeholder:text-fg-subtle"
        />

        <div className="mt-2 flex items-center justify-between gap-3">
          <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
            <button
              type="button"
              className="inline-flex h-8 w-8 items-center justify-center rounded-full text-fg-muted transition hover:bg-surface-2 hover:text-fg"
              onClick={() => fileInputRef.current?.click()}
              aria-label="添加附件"
              title="添加附件（也可直接拖拽文件到输入框）"
            >
              <Paperclip size={17} />
            </button>
            <button
              type="button"
              className={[
                "inline-flex h-8 items-center gap-1.5 rounded-full border px-3 text-xs font-medium transition",
                deepThinkEnabled
                  ? "border-violet-300 bg-violet-50 text-violet-700 dark:border-violet-500/40 dark:bg-violet-500/15 dark:text-violet-200"
                  : "border-line text-fg-muted hover:bg-surface-2 hover:text-fg",
              ].join(" ")}
              aria-pressed={deepThinkEnabled}
              title="深度思考：请求携带 enable_thinking，并展示模型思维链"
              onClick={() => onDeepThinkChange(!deepThinkEnabled)}
            >
              <Atom size={14} aria-hidden />
              DeepThink
            </button>
            {showDocumentParseMode ? (
              <div className="flex items-center gap-0.5 rounded-full border border-line p-0.5" title={activeParseHint}>
                {DOCUMENT_PARSE_MODE_OPTIONS.map((option) => {
                  const selected = option.value === documentParseMode;
                  return (
                    <button
                      key={option.value}
                      type="button"
                      className={[
                        "h-7 rounded-full px-2.5 text-xs transition",
                        selected ? "bg-brand-soft font-medium text-brand-fg" : "text-fg-muted hover:text-fg",
                      ].join(" ")}
                      onClick={() => onDocumentParseModeChange(option.value)}
                      aria-pressed={selected}
                      title={option.hint}
                    >
                      {option.label}
                    </button>
                  );
                })}
              </div>
            ) : null}
          </div>

          {isSending ? (
            <button
              type="button"
              className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-full bg-fg text-app transition hover:opacity-85"
              onClick={onStop}
              aria-label="暂停当前回复"
              title="暂停当前回复"
            >
              <span className="h-3 w-3 rounded-[3px] bg-current" aria-hidden="true" />
            </button>
          ) : (
            <button
              type="button"
              className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-full bg-brand text-white shadow-sm transition hover:bg-brand-hover active:scale-95 disabled:cursor-not-allowed disabled:bg-surface-2 disabled:text-fg-subtle disabled:shadow-none"
              onClick={onSend}
              disabled={disabled}
              aria-label="发送"
              title="发送"
            >
              <ArrowUp size={18} strokeWidth={2.4} />
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
