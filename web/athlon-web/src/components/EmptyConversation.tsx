import { ArrowUpRight } from "lucide-react";
import { EXAMPLE_PROMPTS } from "../lib/config";
import type { ReasoningEffort } from "../lib/reasoning";
import type { DocumentParseMode, FileAttachment } from "../types";
import { Composer, type PendingDocumentItem } from "./Composer";

interface EmptyConversationProps {
  draft: string;
  attachments: FileAttachment[];
  pendingDocuments: PendingDocumentItem[];
  documentParseMode: DocumentParseMode;
  isSending?: boolean;
  isReadingAttachments?: boolean;
  disabled?: boolean;
  onDraftChange: (value: string) => void;
  onDocumentParseModeChange: (value: DocumentParseMode) => void;
  onSend: () => void;
  onStop: () => void;
  onSelectFiles: (files: FileList | null) => void;
  onRemoveFile: (id: string) => void;
  onRemovePendingDocument: (id: string) => void;
  onUseExample: (prompt: string) => void;
  reasoningEffort: ReasoningEffort;
  onReasoningEffortChange: (value: ReasoningEffort) => void;
}

/** Match Athlon chat empty hero: brand title + short supporting line, then composer. */
export function EmptyConversation({ onUseExample, ...composerProps }: EmptyConversationProps) {
  return (
    <div className="relative flex h-full w-full flex-1 overflow-y-auto">
      <div className="relative m-auto w-full max-w-3xl px-6 py-12">
        <div className="mb-7 flex animate-fade-in flex-col items-center text-center">
          <h2 className="font-[Iowan_Old_Style,Palatino_Linotype,Palatino,Book_Antigua,Georgia,serif] text-[clamp(28px,4.2vw,40px)] font-medium tracking-[-0.02em] text-fg">
            Athlon
          </h2>
          <p className="mt-2.5 max-w-md text-[15px] leading-relaxed text-fg-muted">
            只需一个想法，剩下的交给 Athlon。
          </p>
        </div>

        <Composer {...composerProps} autoFocus />

        <div className="mt-6 grid gap-2 sm:grid-cols-3">
          {EXAMPLE_PROMPTS.map((item) => (
            <button
              key={item.id}
              type="button"
              className="group flex flex-col items-start gap-1 rounded-2xl border border-line bg-surface/70 px-4 py-3 text-left transition hover:border-brand/40 hover:bg-surface"
              onClick={() => onUseExample(item.prompt)}
            >
              <span className="flex w-full items-center justify-between text-sm font-medium text-fg">
                {item.label}
                <ArrowUpRight
                  size={14}
                  className="text-fg-subtle transition group-hover:-translate-y-0.5 group-hover:translate-x-0.5 group-hover:text-brand"
                />
              </span>
              <span className="line-clamp-2 text-xs leading-5 text-fg-muted">{item.prompt}</span>
            </button>
          ))}
        </div>
      </div>
    </div>
  );
}
