import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Maximize2, Minimize2 } from "lucide-react";
import { t } from "../../utils/i18n";
import { type AtCompletionItem } from "./composerStore";
import { ipcClient } from "../../protocol/ipc";
import {
  countMentionChips,
  detectCompletionMode,
  getActiveExcludeRange,
  getSerializedCaretOffset,
  hydrateEditor,
  normalizeInsertKey,
  parseMentions,
  serializeEditor,
  setSerializedCaretOffset,
  skillChipLabel,
  tryGetAtQuerySpan,
  tryGetSlashQuerySpan,
} from "./composerMentions";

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
  /** When true, Escape cancels plan revise mode via composer.planAction. */
  isPlanRevising?: boolean;
  onChange: (text: string) => void;
  onSubmit: (text: string) => void;
  onFilesDrop: (files: File[]) => void;
}

interface CompletionSection {
  id: string;
  label: string;
  scope?: string;
  items: Array<{ item: AtCompletionItem; index: number }>;
}

function completionItemLabel(item: AtCompletionItem, mode: "at" | "slash" | null): string {
  if (item.kind === "skill") {
    return skillChipLabel(item.displayText);
  }
  if (mode === "slash" && item.kind === "slashcommand") {
    return `/${item.displayText}`;
  }
  return item.displayText;
}

function inferCompletionMode(
  text: string,
  caretIndex: number,
  items: AtCompletionItem[]
): "at" | "slash" | null {
  const detected = detectCompletionMode(text, caretIndex);
  if (detected) return detected;

  const kinds = items.map((item) => (item.kind || "").toLowerCase());
  if (kinds.some((kind) => kind === "skill" || kind === "mcp" || kind === "slashcommand")) {
    return "slash";
  }
  if (kinds.some((kind) => kind === "file" || kind === "folder")) {
    return "at";
  }
  return null;
}

function buildCompletionSections(
  items: AtCompletionItem[],
  mode: "at" | "slash" | null
): CompletionSection[] {
  const effectiveMode =
    mode ??
    (items.some((item) =>
      ["skill", "mcp", "slashcommand"].includes((item.kind || "").toLowerCase())
    )
      ? "slash"
      : "at");

  const buckets: CompletionSection[] =
    effectiveMode === "slash"
      ? [
          { id: "skills", label: "Skills", items: [] },
          { id: "mcp", label: "MCP", items: [] },
          { id: "commands", label: "Commands", items: [] },
        ]
      : [
          { id: "files", label: "FILE", scope: "this project", items: [] },
          { id: "other", label: "Other", items: [] },
        ];

  items.forEach((item, index) => {
    const kind = (item.kind || "").toLowerCase();
    if (effectiveMode === "slash") {
      if (kind === "skill") buckets[0].items.push({ item, index });
      else if (kind === "mcp") buckets[1].items.push({ item, index });
      else buckets[2].items.push({ item, index });
      return;
    }

    if (kind === "file" || kind === "folder") {
      buckets[0].items.push({ item, index });
    } else {
      buckets[1].items.push({ item, index });
    }
  });

  return buckets.filter((section) => section.items.length > 0);
}

export function ComposerEditor({
  value,
  valueVersion,
  placeholder,
  isEmptyLayout,
  disabled,
  isPlanRevising = false,
  onChange,
  onSubmit,
  onFilesDrop,
}: ComposerEditorProps) {
  const editorRef = useRef<HTMLDivElement>(null);
  const completionPopupRef = useRef<HTMLDivElement>(null);
  const composingRef = useRef(false);
  const syncingDomRef = useRef(false);
  const syncTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const completeTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const hydrateTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const lastVersionRef = useRef(valueVersion);
  const lastEmittedRef = useRef(value);
  const preferredCaretRef = useRef<number | null>(null);
  const completionGenerationRef = useRef(0);
  const displayOverridesRef = useRef(new Map<string, string>());

  const [completionOpen, setCompletionOpen] = useState(false);
  const [completionItems, setCompletionItems] = useState<AtCompletionItem[]>([]);
  const [selectedIndex, setSelectedIndex] = useState(0);
  const [completionMode, setCompletionMode] = useState<"at" | "slash" | null>(null);
  const [expanded, setExpanded] = useState(false);

  const closeCompletion = () => {
    completionGenerationRef.current += 1;
    setCompletionOpen(false);
    setCompletionItems([]);
    setCompletionMode(null);
    void ipcClient.invoke("composer.closeCompletion").catch(() => {});
  };

  const cancelPendingSync = useCallback(() => {
    if (syncTimerRef.current) {
      clearTimeout(syncTimerRef.current);
      syncTimerRef.current = null;
    }
  }, []);

  const resizeEditor = useCallback(() => {
    const el = editorRef.current;
    if (!el) return;
    el.style.height = "auto";
    const minH = isEmptyLayout ? 68 : 28;
    const maxH = expanded ? Math.round(window.innerHeight * 0.52) : 200;
    const next = Math.max(minH, Math.min(maxH, el.scrollHeight));
    el.style.height = `${next}px`;
  }, [isEmptyLayout, expanded]);

  const applyDom = useCallback(
    (text: string, caretIndex?: number) => {
      const el = editorRef.current;
      if (!el) return;
      const caret =
        caretIndex ??
        (document.activeElement === el ? getSerializedCaretOffset(el) : text.length);
      const exclude = getActiveExcludeRange(text, caret);
      syncingDomRef.current = true;
      hydrateEditor(el, text, displayOverridesRef.current, exclude);
      setSerializedCaretOffset(el, caret);
      syncingDomRef.current = false;
      resizeEditor();
    },
    [resizeEditor]
  );

  useEffect(() => {
    if (composingRef.current) return;
    const caretHint = preferredCaretRef.current ?? value.length;
    if (value === lastEmittedRef.current && valueVersion === lastVersionRef.current) {
      // Still ensure DOM exists on first mount / empty clear.
      const el = editorRef.current;
      if (el && serializeEditor(el) !== value) {
        applyDom(value, caretHint);
        preferredCaretRef.current = null;
      }
      return;
    }
    lastEmittedRef.current = value;
    lastVersionRef.current = valueVersion;
    cancelPendingSync();
    applyDom(value, caretHint);
    preferredCaretRef.current = null;
  }, [value, valueVersion, applyDom, cancelPendingSync]);

  useEffect(() => {
    resizeEditor();
  }, [value, isEmptyLayout, resizeEditor]);

  useEffect(() => {
    return ipcClient.subscribeEvent("composer.focus", () => {
      editorRef.current?.focus();
    });
  }, []);

  useEffect(() => {
    return () => {
      if (syncTimerRef.current) clearTimeout(syncTimerRef.current);
      if (completeTimerRef.current) clearTimeout(completeTimerRef.current);
      if (hydrateTimerRef.current) clearTimeout(hydrateTimerRef.current);
    };
  }, []);

  const scheduleCompletion = (text: string, caretIndex: number) => {
    if (completeTimerRef.current) clearTimeout(completeTimerRef.current);
    const mode = detectCompletionMode(text, caretIndex);
    const hasTrigger = mode !== null || text.includes("@") || text.trimStart().startsWith("/");
    if (!hasTrigger) {
      completionGenerationRef.current += 1;
      if (completionOpen) {
        setCompletionOpen(false);
        setCompletionItems([]);
        setCompletionMode(null);
        void ipcClient.invoke("composer.closeCompletion").catch(() => {});
      }
      return;
    }

    const generation = ++completionGenerationRef.current;
    completeTimerRef.current = setTimeout(() => {
      void ipcClient
        .invoke<CompletionResponse>("composer.complete", { text, caretIndex })
        .then((res) => {
          if (generation !== completionGenerationRef.current) return;
          if (res && res.isOpen && res.items.length > 0) {
            setCompletionOpen(true);
            setCompletionItems(res.items);
            setCompletionMode(inferCompletionMode(text, caretIndex, res.items));
            setSelectedIndex(
              res.selectedIndex >= 0 && res.selectedIndex < res.items.length
                ? res.selectedIndex
                : 0
            );
          } else {
            setCompletionOpen(false);
            setCompletionItems([]);
            setCompletionMode(null);
          }
        })
        .catch(() => {});
    }, 60);
  };

  const emitTextChange = (nextText: string, caretIndex: number, rehydrate = false) => {
    lastEmittedRef.current = nextText;
    onChange(nextText);
    if (syncTimerRef.current) clearTimeout(syncTimerRef.current);
    syncTimerRef.current = setTimeout(() => {
      syncTimerRef.current = null;
      void ipcClient.invoke("composer.setText", { text: nextText }).catch(() => {});
    }, 80);
    scheduleCompletion(nextText, caretIndex);

    if (rehydrate) {
      if (hydrateTimerRef.current) clearTimeout(hydrateTimerRef.current);
      hydrateTimerRef.current = setTimeout(() => {
        hydrateTimerRef.current = null;
        if (!composingRef.current) {
          applyDom(nextText, caretIndex);
        }
      }, 0);
    }
  };

  const readEditorState = () => {
    const el = editorRef.current;
    if (!el) return { text: value, caretIndex: value.length };
    const text = serializeEditor(el);
    const caretIndex = getSerializedCaretOffset(el);
    return { text, caretIndex };
  };

  const acceptCompletion = async (idx: number) => {
    if (completeTimerRef.current) {
      clearTimeout(completeTimerRef.current);
      completeTimerRef.current = null;
    }
    completionGenerationRef.current += 1;

    const { text, caretIndex } = readEditorState();
    const selected = completionItems[idx];
    try {
      const res = await ipcClient.invoke<AcceptCompletionResponse>("composer.acceptCompletion", {
        text,
        caretIndex,
        index: idx,
      });
      setCompletionOpen(false);
      setCompletionItems([]);
      setCompletionMode(null);
      if (res?.accepted) {
        if (selected) {
          displayOverridesRef.current.set(
            normalizeInsertKey(selected.insertText),
            selected.displayText
          );
        }
        preferredCaretRef.current = res.caretIndex;
        lastEmittedRef.current = res.text;
        // Hydrate synchronously so the following host value sync does not place the caret
        // with a stale offset still sitting inside the old /query or @query.
        applyDom(res.text, res.caretIndex);
        onChange(res.text);
        const caret = res.caretIndex;
        const restoreFocus = () => {
          const el = editorRef.current;
          if (!el || el.getAttribute("contenteditable") === "false") return;
          el.focus({ preventScroll: true });
          setSerializedCaretOffset(el, preferredCaretRef.current ?? caret);
        };
        restoreFocus();
        // Popup unmount + host value sync can steal focus in WebView2; restore after paint.
        requestAnimationFrame(() => {
          restoreFocus();
          requestAnimationFrame(restoreFocus);
        });
      }
    } catch {
      setCompletionOpen(false);
      setCompletionMode(null);
    }
  };

  const handleInput = () => {
    if (syncingDomRef.current || composingRef.current) return;
    const { text, caretIndex } = readEditorState();
    // Only rehydrate when a mention token is missing its chip. Rebuilding on every keypress
    // after @file / //skill:… permanently breaks typing in WebView2.
    const activeExclude = getActiveExcludeRange(text, caretIndex);
    const mentions = activeExclude ? [] : parseMentions(text);
    const shouldHydrate =
      !activeExclude && mentions.length > countMentionChips(editorRef.current);
    emitTextChange(text, caretIndex, shouldHydrate);
  };

  const handleKeyDown = (e: React.KeyboardEvent<HTMLDivElement>) => {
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
        setCompletionMode(null);
        void ipcClient.invoke("composer.closeCompletion").catch(() => {});
        return;
      }
    }

    if (e.key === "Escape" && isPlanRevising) {
      e.preventDefault();
      void ipcClient.invoke("composer.planAction", { action: "cancelRevise" }).catch(() => {});
      return;
    }

    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      cancelPendingSync();
      const { text } = readEditorState();
      onSubmit(text);
    }

    // Backspace on/near a chip deletes the whole chip atomically.
    if (e.key === "Backspace") {
      const el = editorRef.current;
      const sel = window.getSelection();
      if (!el || !sel || !sel.isCollapsed || sel.rangeCount === 0) return;
      const range = sel.getRangeAt(0);
      const node = range.startContainer;
      const chipBefore =
        range.startOffset === 0
          ? findChipBefore(node, el)
          : node.nodeType === Node.ELEMENT_NODE && range.startOffset > 0
            ? ((node as HTMLElement).childNodes[range.startOffset - 1] as HTMLElement | null)
            : null;
      const chip =
        chipBefore && chipBefore.nodeType === Node.ELEMENT_NODE && (chipBefore as HTMLElement).hasAttribute?.("data-mention-insert")
          ? (chipBefore as HTMLElement)
          : null;
      if (chip) {
        e.preventDefault();
        chip.remove();
        handleInput();
      }
    }
  };

  const handlePaste = (e: React.ClipboardEvent<HTMLDivElement>) => {
    const items = e.clipboardData?.items;
    if (items) {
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
    }

    // Prefer plain text paste so we can hydrate mention tokens.
    const plain = e.clipboardData?.getData("text/plain");
    if (plain != null) {
      e.preventDefault();
      document.execCommand("insertText", false, plain);
      const { text, caretIndex } = readEditorState();
      emitTextChange(text, caretIndex, true);
    }
  };

  const handleDrop = (e: React.DragEvent<HTMLDivElement>) => {
    const files = e.dataTransfer?.files;
    if (files && files.length > 0) {
      e.preventDefault();
      onFilesDrop(Array.from(files));
    }
  };

  const sections = useMemo(
    () => buildCompletionSections(completionItems, completionMode),
    [completionItems, completionMode]
  );

  useEffect(() => {
    if (!completionOpen) return;
    const onPointerDown = (event: PointerEvent) => {
      const target = event.target as Node | null;
      if (!target) return;
      if (completionPopupRef.current?.contains(target) || editorRef.current?.contains(target)) {
        return;
      }
      closeCompletion();
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") closeCompletion();
    };
    const onOverlayDismiss = () => closeCompletion();
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    window.addEventListener("athlon:dismiss-overlays", onOverlayDismiss);
    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
      window.removeEventListener("athlon:dismiss-overlays", onOverlayDismiss);
    };
  }, [completionOpen]);

  const popupTitle =
    completionMode === "slash"
      ? "Skills"
      : completionMode === "at"
        ? "Reference anything"
        : "Suggestions";

  const isEmpty = !value;

  return (
    <div className={`composer-editor-wrap${expanded ? " is-expanded" : ""}`}>
      <button
        type="button"
        className="composer-expand-btn"
        title={expanded ? t("collapseComposer", "Collapse composer") : t("expandComposer", "Expand composer")}
        aria-label={expanded ? t("collapseComposer", "Collapse composer") : t("expandComposer", "Expand composer")}
        onClick={() => setExpanded((prev) => !prev)}
      >
        {expanded ? <Minimize2 size={13} /> : <Maximize2 size={13} />}
      </button>
      {completionOpen && completionItems.length > 0 ? (
        <div
          ref={completionPopupRef}
          className="composer-completion-popup"
          role="listbox"
          aria-label={popupTitle}
        >
          <div className="composer-completion-title">{popupTitle}</div>
          {sections.map((section) => (
            <div key={section.id} className="composer-completion-section">
              {section.label !== popupTitle || section.scope || sections.length > 1 ? (
                <div className="composer-completion-section-header">
                  <span className="composer-completion-section-label">{section.label}</span>
                  {section.scope ? (
                    <span className="composer-completion-section-scope">{section.scope}</span>
                  ) : null}
                </div>
              ) : null}
              {section.items.map(({ item, index }) => (
                <button
                  key={`${item.kind}-${item.insertText}-${index}`}
                  type="button"
                  role="option"
                  aria-selected={index === selectedIndex}
                  className={`composer-completion-item${index === selectedIndex ? " is-selected" : ""}`}
                  onMouseDown={(e) => {
                    e.preventDefault();
                    void acceptCompletion(index);
                  }}
                >
                  <span className={`composer-completion-kind kind-${(item.kind || "file").toLowerCase()}`}>
                    {(item.kind || "file").slice(0, 1).toUpperCase()}
                  </span>
                  <span className="composer-completion-primary">
                    {completionItemLabel(item, completionMode)}
                  </span>
                  {item.detail ? (
                    <span className="composer-completion-secondary">{item.detail}</span>
                  ) : null}
                </button>
              ))}
            </div>
          ))}
        </div>
      ) : null}

      <div
        ref={editorRef}
        className={`composer-editor${isEmptyLayout ? " is-empty-layout" : ""}${isEmpty ? " is-empty" : ""}`}
        contentEditable={!disabled}
        role="textbox"
        aria-multiline="true"
        aria-placeholder={placeholder}
        data-placeholder={placeholder}
        data-value={value}
        suppressContentEditableWarning
        onInput={handleInput}
        onCompositionStart={() => {
          composingRef.current = true;
        }}
        onCompositionEnd={() => {
          composingRef.current = false;
          const { text, caretIndex } = readEditorState();
          emitTextChange(text, caretIndex, true);
        }}
        onKeyDown={handleKeyDown}
        onPaste={handlePaste}
        onDragOver={(e) => {
          if (e.dataTransfer?.types?.includes("Files")) {
            e.preventDefault();
          }
        }}
        onDrop={handleDrop}
        onClick={() => {
          // Keep completion query in sync with caret moves.
          if (!completionOpen) return;
          const { text, caretIndex } = readEditorState();
          const mode =
            tryGetAtQuerySpan(text, caretIndex) != null
              ? "at"
              : tryGetSlashQuerySpan(text, caretIndex) != null
                ? "slash"
                : null;
          setCompletionMode(mode);
        }}
      />
    </div>
  );
}

function findChipBefore(node: Node, root: HTMLElement): HTMLElement | null {
  let current: Node | null = node;
  if (current === root) return null;

  if (current.nodeType === Node.TEXT_NODE) {
    const prev = current.previousSibling;
    if (prev && prev.nodeType === Node.ELEMENT_NODE && (prev as HTMLElement).hasAttribute("data-mention-insert")) {
      return prev as HTMLElement;
    }
    current = current.parentNode;
  }

  while (current && current !== root) {
    const prev = current.previousSibling;
    if (prev) {
      if (prev.nodeType === Node.ELEMENT_NODE && (prev as HTMLElement).hasAttribute("data-mention-insert")) {
        return prev as HTMLElement;
      }
      // Walk into previous element's last chip if nested.
      let probe: Node | null = prev;
      while (probe && probe.lastChild) probe = probe.lastChild;
      if (
        probe &&
        probe.nodeType === Node.ELEMENT_NODE &&
        (probe as HTMLElement).hasAttribute("data-mention-insert")
      ) {
        return probe as HTMLElement;
      }
    }
    current = current.parentNode;
  }
  return null;
}
