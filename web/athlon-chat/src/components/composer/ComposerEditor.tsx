import { useCallback, useEffect, useRef, useState } from "react";
import { type AtCompletionItem } from "../../state/composerStore";
import { ipcClient } from "../../protocol/ipc";

interface CompletionResponse {
  isOpen: boolean;
  selectedIndex: number;
  items: AtCompletionItem[];
}

interface AcceptCompletionResponse {
  accepted: boolean;
  text: string;
  caretIndex: number;
}

export interface ComposerEditorProps {
  value: string;
  valueVersion: number;
  placeholder: string;
  isEmptyLayout: boolean;
  disabled?: boolean;
  onChange: (text: string) => void;
  onSubmit: (text: string) => void;
  onFilesDrop: (files: File[]) => void;
}

export function ComposerEditor({
  value,
  valueVersion,
  placeholder,
  isEmptyLayout,
  disabled,
  onChange,
  onSubmit,
  onFilesDrop,
}: ComposerEditorProps) {
  const textareaRef = useRef<HTMLTextAreaElement>(null);
  const composingRef = useRef(false);
  const syncTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const completeTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const lastVersionRef = useRef(valueVersion);
  const lastEmittedRef = useRef(value);

  const [completionOpen, setCompletionOpen] = useState(false);
  const [completionItems, setCompletionItems] = useState<AtCompletionItem[]>([]);
  const [selectedIndex, setSelectedIndex] = useState(0);

  const cancelPendingSync = useCallback(() => {
    if (syncTimerRef.current) {
      clearTimeout(syncTimerRef.current);
      syncTimerRef.current = null;
    }
  }, []);

  const resizeTextarea = useCallback(() => {
    const el = textareaRef.current;
    if (!el) return;
    el.style.height = "auto";
    const minH = isEmptyLayout ? 68 : 28;
    const maxH = 200;
    const next = Math.max(minH, Math.min(maxH, el.scrollHeight));
    el.style.height = `${next}px`;
  }, [isEmptyLayout]);

  useEffect(() => {
    resizeTextarea();
  }, [value, isEmptyLayout, resizeTextarea]);

  // Host / optimistic clear changed the value — drop any pending setText so it
  // cannot resurrect the previous draft after send.
  useEffect(() => {
    if (value === lastEmittedRef.current) return;
    lastEmittedRef.current = value;
    cancelPendingSync();
    if (valueVersion !== lastVersionRef.current) {
      lastVersionRef.current = valueVersion;
    }
    resizeTextarea();
  }, [value, valueVersion, cancelPendingSync, resizeTextarea]);

  useEffect(() => {
    return ipcClient.subscribeEvent("composer.focus", () => {
      textareaRef.current?.focus();
    });
  }, []);

  useEffect(() => {
    return () => {
      if (syncTimerRef.current) clearTimeout(syncTimerRef.current);
      if (completeTimerRef.current) clearTimeout(completeTimerRef.current);
    };
  }, []);

  const scheduleCompletion = (text: string, caretIndex: number) => {
    if (completeTimerRef.current) clearTimeout(completeTimerRef.current);
    // Quick bailout when neither '@' nor leading '/' is present
    const hasTrigger = text.includes("@") || text.trimStart().startsWith("/");
    if (!hasTrigger) {
      if (completionOpen) {
        setCompletionOpen(false);
        setCompletionItems([]);
        void ipcClient.invoke("composer.closeCompletion").catch(() => {});
      }
      return;
    }

    completeTimerRef.current = setTimeout(() => {
      void ipcClient
        .invoke<CompletionResponse>("composer.complete", { text, caretIndex })
        .then((res) => {
          if (res && res.isOpen && res.items.length > 0) {
            setCompletionOpen(true);
            setCompletionItems(res.items);
            setSelectedIndex(
              res.selectedIndex >= 0 && res.selectedIndex < res.items.length
                ? res.selectedIndex
                : 0
            );
          } else {
            setCompletionOpen(false);
            setCompletionItems([]);
          }
        })
        .catch(() => {});
    }, 60);
  };

  const handleTextChange = (nextText: string, caretIndex: number) => {
    lastEmittedRef.current = nextText;
    onChange(nextText);
    if (syncTimerRef.current) clearTimeout(syncTimerRef.current);
    syncTimerRef.current = setTimeout(() => {
      syncTimerRef.current = null;
      void ipcClient.invoke("composer.setText", { text: nextText }).catch(() => {});
    }, 80);
    scheduleCompletion(nextText, caretIndex);
  };

  const acceptCompletion = async (idx: number) => {
    const el = textareaRef.current;
    const caretIndex = el?.selectionStart ?? value.length;
    try {
      const res = await ipcClient.invoke<AcceptCompletionResponse>("composer.acceptCompletion", {
        text: value,
        caretIndex,
        index: idx,
      });
      setCompletionOpen(false);
      setCompletionItems([]);
      if (res?.accepted) {
        onChange(res.text);
        requestAnimationFrame(() => {
          if (textareaRef.current) {
            textareaRef.current.focus();
            textareaRef.current.setSelectionRange(res.caretIndex, res.caretIndex);
          }
        });
      }
    } catch {
      setCompletionOpen(false);
    }
  };

  const handleKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    const native = e.nativeEvent as KeyboardEvent;
    const isImeComposing =
      composingRef.current || native.isComposing || native.keyCode === 229;

    if (isImeComposing) {
      return;
    }

    if (completionOpen && completionItems.length > 0) {
      if (e.key === "ArrowDown") {
        e.preventDefault();
        setSelectedIndex((prev) => (prev + 1) % completionItems.length);
        return;
      }
      if (e.key === "ArrowUp") {
        e.preventDefault();
        setSelectedIndex((prev) => (prev - 1 + completionItems.length) % completionItems.length);
        return;
      }
      if (e.key === "Tab" || e.key === "Enter") {
        e.preventDefault();
        void acceptCompletion(selectedIndex);
        return;
      }
      if (e.key === "Escape") {
        e.preventDefault();
        setCompletionOpen(false);
        setCompletionItems([]);
        void ipcClient.invoke("composer.closeCompletion").catch(() => {});
        return;
      }
    }

    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      cancelPendingSync();
      onSubmit(value);
    }
  };

  const handlePaste = (e: React.ClipboardEvent<HTMLTextAreaElement>) => {
    const items = e.clipboardData?.items;
    if (!items) return;
    for (let i = 0; i < items.length; i++) {
      const item = items[i];
      if (item.kind === "file" && item.type.startsWith("image/")) {
        const file = item.getAsFile();
        if (!file) continue;
        e.preventDefault();
        const reader = new FileReader();
        reader.onload = () => {
          const result = typeof reader.result === "string" ? reader.result : "";
          const comma = result.indexOf(",");
          const base64 = comma >= 0 ? result.slice(comma + 1) : result;
          if (base64) {
            void ipcClient
              .invoke("composer.pasteImageBase64", {
                base64,
                mimeType: file.type || "image/png",
                fileName: file.name || "clipboard.png",
              })
              .catch(() => {});
          }
        };
        reader.readAsDataURL(file);
        return;
      }
    }
  };

  const handleDrop = (e: React.DragEvent<HTMLTextAreaElement>) => {
    const files = e.dataTransfer?.files;
    if (files && files.length > 0) {
      e.preventDefault();
      onFilesDrop(Array.from(files));
    }
  };

  return (
    <div className="composer-editor-wrap">
      {completionOpen && completionItems.length > 0 ? (
        <div className="composer-completion-popup" role="listbox">
          {completionItems.map((item, idx) => (
            <button
              key={`${item.kind}-${item.insertText}-${idx}`}
              type="button"
              role="option"
              aria-selected={idx === selectedIndex}
              className={`composer-completion-item${idx === selectedIndex ? " is-selected" : ""}`}
              onMouseDown={(e) => {
                e.preventDefault();
                void acceptCompletion(idx);
              }}
            >
              <span className="composer-completion-primary">{item.displayText}</span>
              {item.detail ? (
                <span className="composer-completion-secondary">{item.detail}</span>
              ) : null}
              {item.badge ? <span className="composer-completion-badge">{item.badge}</span> : null}
            </button>
          ))}
        </div>
      ) : null}

      <textarea
        ref={textareaRef}
        className={`composer-textarea${isEmptyLayout ? " is-empty-layout" : ""}`}
        value={value}
        disabled={disabled}
        placeholder={placeholder}
        rows={1}
        onChange={(e) => handleTextChange(e.target.value, e.target.selectionStart ?? e.target.value.length)}
        onCompositionStart={() => {
          composingRef.current = true;
        }}
        onCompositionEnd={(e) => {
          composingRef.current = false;
          const target = e.currentTarget;
          handleTextChange(target.value, target.selectionStart ?? target.value.length);
        }}
        onKeyDown={handleKeyDown}
        onPaste={handlePaste}
        onDragOver={(e) => {
          if (e.dataTransfer?.types?.includes("Files")) {
            e.preventDefault();
          }
        }}
        onDrop={handleDrop}
      />
    </div>
  );
}
