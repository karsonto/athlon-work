import { useEffect, useSyncExternalStore } from "react";
import ReactMarkdown from "react-markdown";
import remarkGfm from "remark-gfm";
import { Code2, Eye, Save, X } from "lucide-react";
import { editorStore, type EditorStateSnapshot } from "../../state/editorStore";
import { ipcClient } from "../../protocol/ipc";
import { CodeMirrorEditor } from "./CodeMirrorEditor";

export function EditorPane() {
  const state = useSyncExternalStore(
    editorStore.subscribe,
    editorStore.getSnapshot,
    editorStore.getSnapshot
  );

  useEffect(() => {
    void ipcClient
      .invoke<Partial<EditorStateSnapshot>>("editor.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          editorStore.applyPatch(1, snap);
        }
      })
      .catch(() => {});
  }, []);

  if (!state.hasOpenTabs || !state.active) {
    return null;
  }

  const active = state.active;
  const showPreview = active.canPreview && active.viewMode === "preview";

  return (
    <section className="editor-pane" data-testid="editor-pane">
      <div className="editor-tabbar">
        <div className="editor-tabs-scroll">
          {state.tabs.map((tab) => {
            const isActive = tab.path === state.activePath;
            return (
              <div key={tab.path} className={`ws-tab${isActive ? " is-active" : ""}`}>
                <button
                  type="button"
                  className="ws-tab-btn"
                  title={tab.pathLabel}
                  onClick={() =>
                    void ipcClient.invoke("editor.selectTab", { path: tab.path }).catch(() => {})
                  }
                >
                  <span className="ws-tab-title">{tab.tabTitle}</span>
                </button>
                <button
                  type="button"
                  className="ws-tab-close"
                  aria-label={`Close ${tab.displayName}`}
                  onClick={() =>
                    void ipcClient.invoke("editor.closeTab", { path: tab.path }).catch(() => {})
                  }
                >
                  <X size={12} />
                </button>
              </div>
            );
          })}
        </div>

        <div className="editor-actions">
          {active.canPreview ? (
            <button
              type="button"
              className="nav-icon-btn"
              title={showPreview ? "Code" : "Preview"}
              aria-label={showPreview ? "Code" : "Preview"}
              onClick={() =>
                void ipcClient
                  .invoke("editor.setViewMode", { mode: showPreview ? "code" : "preview" })
                  .catch(() => {})
              }
            >
              {showPreview ? <Code2 size={14} /> : <Eye size={14} />}
            </button>
          ) : null}

          {!active.isReadOnly ? (
            <button
              type="button"
              className="nav-icon-btn"
              title="Save (Ctrl+S)"
              aria-label="Save"
              disabled={!active.isDirty}
              onClick={() =>
                void ipcClient.invoke("editor.save", { path: active.path }).catch(() => {})
              }
            >
              <Save size={14} />
            </button>
          ) : null}
        </div>
      </div>

      <div className="editor-breadcrumb" title={active.pathLabel}>
        {active.pathLabel}
        {active.isReadOnly ? <span className="editor-readonly-badge">Read-only</span> : null}
      </div>

      <div className="editor-body">
        {showPreview ? (
          active.isHtml ? (
            <iframe
              className="editor-html-preview"
              title={active.displayName}
              sandbox="allow-scripts"
              srcDoc={active.content}
            />
          ) : (
            <div className="editor-md-preview msg-markdown">
              <ReactMarkdown remarkPlugins={[remarkGfm]}>{active.content}</ReactMarkdown>
            </div>
          )
        ) : (
          <CodeMirrorEditor
            path={active.path}
            value={active.content}
            readOnly={active.isReadOnly}
            onChange={(next) =>
              void ipcClient
                .invoke("editor.setContent", { path: active.path, content: next })
                .catch(() => {})
            }
            onSave={() =>
              void ipcClient.invoke("editor.save", { path: active.path }).catch(() => {})
            }
          />
        )}
      </div>
    </section>
  );
}
