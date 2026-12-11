import { useEffect, useRef } from "react";
import { EditorState, type Extension } from "@codemirror/state";
import { EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter } from "@codemirror/view";
import { defaultKeymap, history, historyKeymap } from "@codemirror/commands";
import { defaultHighlightStyle, syntaxHighlighting, bracketMatching } from "@codemirror/language";
import { searchKeymap, highlightSelectionMatches } from "@codemirror/search";
import { javascript } from "@codemirror/lang-javascript";
import { json } from "@codemirror/lang-json";
import { markdown } from "@codemirror/lang-markdown";
import { python } from "@codemirror/lang-python";
import { html } from "@codemirror/lang-html";
import { css } from "@codemirror/lang-css";
import { xml } from "@codemirror/lang-xml";

export interface CodeMirrorEditorProps {
  path: string;
  value: string;
  readOnly: boolean;
  onChange: (next: string) => void;
  onSave: () => void;
}

function languageExtensionForPath(path: string): Extension[] {
  const lower = path.toLowerCase();
  if (lower.endsWith(".ts") || lower.endsWith(".tsx")) {
    return [javascript({ typescript: true, jsx: lower.endsWith(".tsx") })];
  }
  if (lower.endsWith(".js") || lower.endsWith(".jsx") || lower.endsWith(".mjs") || lower.endsWith(".cjs")) {
    return [javascript({ jsx: lower.endsWith(".jsx") })];
  }
  if (lower.endsWith(".json") || lower.endsWith(".jsonc")) {
    return [json()];
  }
  if (lower.endsWith(".md") || lower.endsWith(".markdown")) {
    return [markdown()];
  }
  if (lower.endsWith(".py") || lower.endsWith(".pyw")) {
    return [python()];
  }
  if (lower.endsWith(".html") || lower.endsWith(".htm")) {
    return [html()];
  }
  if (lower.endsWith(".css") || lower.endsWith(".scss") || lower.endsWith(".less")) {
    return [css()];
  }
  if (lower.endsWith(".xml") || lower.endsWith(".xaml") || lower.endsWith(".csproj") || lower.endsWith(".svg")) {
    return [xml()];
  }
  return [];
}

const editorTheme = EditorView.theme({
  "&": {
    height: "100%",
    backgroundColor: "var(--chat-bg, #121215)",
    color: "var(--assistant-text, #f4f4f5)",
    fontFamily: "var(--font-mono, ui-monospace, SFMono-Regular, Menlo, monospace)",
    fontSize: "13px",
  },
  ".cm-scroller": {
    overflow: "auto",
    lineHeight: "1.55",
  },
  ".cm-gutters": {
    backgroundColor: "var(--chat-bg, #121215)",
    color: "var(--c-muted, #888)",
    borderRight: "1px solid var(--border, rgba(255,255,255,0.08))",
  },
  ".cm-activeLine, .cm-activeLineGutter": {
    backgroundColor: "var(--c-hover-tint, rgba(255,255,255,0.04))",
  },
  ".cm-cursor": {
    borderLeftColor: "var(--c-accent, #6d7cff)",
  },
});

export function CodeMirrorEditor({
  path,
  value,
  readOnly,
  onChange,
  onSave,
}: CodeMirrorEditorProps) {
  const hostRef = useRef<HTMLDivElement>(null);
  const viewRef = useRef<EditorView | null>(null);
  const callbacksRef = useRef({ onChange, onSave });
  callbacksRef.current = { onChange, onSave };

  useEffect(() => {
    const parent = hostRef.current;
    if (!parent) return;

    const state = EditorState.create({
      doc: value,
      extensions: [
        lineNumbers(),
        highlightActiveLine(),
        highlightActiveLineGutter(),
        history(),
        bracketMatching(),
        highlightSelectionMatches(),
        syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
        EditorState.readOnly.of(readOnly),
        EditorView.editable.of(!readOnly),
        ...languageExtensionForPath(path),
        editorTheme,
        keymap.of([
          {
            key: "Mod-s",
            run: () => {
              callbacksRef.current.onSave();
              return true;
            },
          },
          ...defaultKeymap,
          ...historyKeymap,
          ...searchKeymap,
        ]),
        EditorView.updateListener.of((update) => {
          if (update.docChanged) {
            callbacksRef.current.onChange(update.state.doc.toString());
          }
        }),
      ],
    });

    const view = new EditorView({ state, parent });
    viewRef.current = view;

    return () => {
      view.destroy();
      viewRef.current = null;
    };
    // Recreate editor when switching file path or read-only mode.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, readOnly]);

  useEffect(() => {
    const view = viewRef.current;
    if (!view) return;
    const current = view.state.doc.toString();
    if (current !== value) {
      view.dispatch({
        changes: { from: 0, to: current.length, insert: value },
      });
    }
  }, [value]);

  return <div ref={hostRef} className="cm-editor-host" data-testid="codemirror-host" />;
}
