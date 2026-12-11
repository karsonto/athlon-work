import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { useNativeSlotReporter } from "../../protocol/nativeSlot";
import {
  ChevronDown,
  ChevronRight,
  FileCode2,
  Folder,
  FolderOpen,
  GitBranch,
  Globe,
  Maximize2,
  Minimize2,
  Monitor,
  Plus,
  Sparkles,
  Terminal,
  X,
} from "lucide-react";
import {
  workspaceStore,
  type WorkspaceStateSnapshot,
  type WorkspaceTreeNode,
} from "../../state/workspaceStore";
import { ipcClient } from "../../protocol/ipc";

function TabIcon({ kind }: { kind: string }) {
  switch (kind) {
    case "browser":
      return <Globe size={13} />;
    case "terminal":
      return <Terminal size={13} />;
    case "skills":
      return <Sparkles size={13} />;
    case "changes":
      return <GitBranch size={13} />;
    default:
      return <Folder size={13} />;
  }
}

function FileTreeBranch({
  nodes,
  depth,
}: {
  nodes: WorkspaceTreeNode[];
  depth: number;
}) {
  return (
    <>
      {nodes.map((node, idx) => (
        <div key={`${node.path || node.name}-${idx}`}>
          <button
            type="button"
            className="ws-tree-row"
            style={{ paddingLeft: `${8 + depth * 14}px` }}
            title={node.path || node.name}
            disabled={node.isPlaceholder}
            onClick={() => {
              if (node.isPlaceholder) return;
              if (node.isDirectory) {
                void ipcClient.invoke("workspace.expandNode", { path: node.path }).catch(() => {});
              } else {
                void ipcClient.invoke("workspace.openFile", { path: node.path }).catch(() => {});
              }
            }}
          >
            {node.isDirectory ? (
              node.isExpanded ? (
                <ChevronDown size={13} />
              ) : (
                <ChevronRight size={13} />
              )
            ) : (
              <span className="ws-tree-spacer" />
            )}
            {node.isDirectory ? (
              node.isExpanded ? (
                <FolderOpen size={14} />
              ) : (
                <Folder size={14} />
              )
            ) : (
              <FileCode2 size={14} />
            )}
            <span className="ws-tree-name">{node.name}</span>
          </button>
          {node.isDirectory && node.isExpanded && node.children.length > 0 ? (
            <FileTreeBranch nodes={node.children} depth={depth + 1} />
          ) : null}
        </div>
      ))}
    </>
  );
}

export function WorkspacePane() {
  const state = useSyncExternalStore(
    workspaceStore.subscribe,
    workspaceStore.getSnapshot,
    workspaceStore.getSnapshot
  );
  const [addOpen, setAddOpen] = useState(false);
  const [skillQuery, setSkillQuery] = useState("");
  const nativeSlotRef = useRef<HTMLDivElement>(null);
  // A native Browser/Terminal host covers the slot; hide it while the add-tab menu is open so
  // the menu (drawn by the page) is not hidden underneath it.
  useNativeSlotReporter(nativeSlotRef, state.isNativeHosted && !addOpen);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<WorkspaceStateSnapshot>>("workspace.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          workspaceStore.applyPatch(1, snap);
        }
      })
      .catch(() => {});
  }, []);

  const openKind = (kind: string) => {
    setAddOpen(false);
    void ipcClient.invoke("workspace.openTab", { kind }).catch(() => {});
  };

  const filteredSkills = state.skills.filter((s) => {
    const q = skillQuery.trim().toLowerCase();
    if (!q) return true;
    return s.name.toLowerCase().includes(q) || s.description.toLowerCase().includes(q);
  });

  const selectedChangedFile =
    state.changes?.files.find((f) => f.path === state.changes?.selectedPath) ||
    state.changes?.files[0] ||
    null;

  return (
    <div className={`ws-pane${state.isNativeHosted ? " is-header-only" : ""}`}>
      {!state.isEmpty ? (
        <div className="ws-tabbar">
          <div className="ws-tabs-scroll">
            {state.tabs.map((tab) => {
              const active = tab.id === state.activeTabId;
              return (
                <div key={tab.id} className={`ws-tab${active ? " is-active" : ""}`}>
                  <button
                    type="button"
                    className="ws-tab-btn"
                    title={tab.title}
                    onClick={() =>
                      void ipcClient.invoke("workspace.selectTab", { id: tab.id }).catch(() => {})
                    }
                  >
                    <TabIcon kind={tab.kind} />
                    <span className="ws-tab-title">{tab.title}</span>
                  </button>
                  {tab.canClose ? (
                    <button
                      type="button"
                      className="ws-tab-close"
                      aria-label={`Close ${tab.title}`}
                      onClick={() =>
                        void ipcClient.invoke("workspace.closeTab", { id: tab.id }).catch(() => {})
                      }
                    >
                      <X size={12} />
                    </button>
                  ) : null}
                </div>
              );
            })}

            <div className="ws-add-anchor">
              <button
                type="button"
                className="nav-icon-btn"
                title="Add tab"
                aria-label="Add tab"
                onClick={() => setAddOpen((prev) => !prev)}
              >
                <Plus size={14} />
              </button>
              {addOpen ? (
                <div className="ws-add-popover">
                  <button type="button" className="composer-menu-item" onClick={() => openKind("changes")}>
                    <GitBranch size={13} />
                    <span>{state.labels.changes}</span>
                  </button>
                  <button type="button" className="composer-menu-item" onClick={() => openKind("browser")}>
                    <Globe size={13} />
                    <span>{state.labels.browser}</span>
                  </button>
                  <button type="button" className="composer-menu-item" onClick={() => openKind("terminal")}>
                    <Terminal size={13} />
                    <span>{state.labels.terminal}</span>
                  </button>
                  <button type="button" className="composer-menu-item" onClick={() => openKind("files")}>
                    <Folder size={13} />
                    <span>{state.labels.files}</span>
                  </button>
                  <button type="button" className="composer-menu-item" onClick={() => openKind("skills")}>
                    <Sparkles size={13} />
                    <span>{state.labels.skills}</span>
                  </button>
                  <button
                    type="button"
                    className="composer-menu-item"
                    onClick={() => openKind("computeruse")}
                  >
                    <Monitor size={13} />
                    <span>{state.labels.computerUse}</span>
                  </button>
                </div>
              ) : null}
            </div>
          </div>

          {state.canMaximize ? (
            <button
              type="button"
              className="nav-icon-btn"
              title={state.isMaximized ? "Restore" : "Maximize"}
              aria-label={state.isMaximized ? "Restore" : "Maximize"}
              onClick={() => void ipcClient.invoke("workspace.toggleMaximize").catch(() => {})}
            >
              {state.isMaximized ? <Minimize2 size={14} /> : <Maximize2 size={14} />}
            </button>
          ) : null}
        </div>
      ) : null}

      {state.isNativeHosted ? <div ref={nativeSlotRef} className="ws-native-slot" /> : null}

      {!state.isNativeHosted ? (
        <div className="ws-content">
          {state.isEmpty ? (
            <div className="ws-launcher-grid">
              <button type="button" className="ws-launcher-card" onClick={() => openKind("changes")}>
                <GitBranch size={18} />
                <span>{state.labels.changes}</span>
              </button>
              <button type="button" className="ws-launcher-card" onClick={() => openKind("browser")}>
                <Globe size={18} />
                <span>{state.labels.browser}</span>
              </button>
              <button
                type="button"
                className="ws-launcher-card"
                onClick={() => openKind("terminal")}
              >
                <Terminal size={18} />
                <span>{state.labels.terminal}</span>
              </button>
              <button type="button" className="ws-launcher-card" onClick={() => openKind("files")}>
                <Folder size={18} />
                <span>{state.labels.files}</span>
              </button>
              <button type="button" className="ws-launcher-card" onClick={() => openKind("skills")}>
                <Sparkles size={18} />
                <span>{state.labels.skills}</span>
              </button>
              <button
                type="button"
                className="ws-launcher-card"
                onClick={() => openKind("computeruse")}
              >
                <Monitor size={18} />
                <span>{state.labels.computerUse}</span>
              </button>
            </div>
          ) : state.activeTabKind === "files" ? (
            <div className="ws-files-panel">
              {state.files.length === 0 ? (
                <div className="nav-empty-text">No workspace files</div>
              ) : (
                <FileTreeBranch nodes={state.files} depth={0} />
              )}
            </div>
          ) : state.activeTabKind === "skills" ? (
            <div className="ws-skills-panel">
              <input
                type="text"
                className="ws-search-input"
                placeholder="Filter skills..."
                value={skillQuery}
                onChange={(e) => setSkillQuery(e.target.value)}
              />
              <div className="ws-skills-list">
                {filteredSkills.map((skill) => (
                  <div key={skill.name} className="ws-skill-card">
                    <div className="ws-skill-info">
                      <div className="ws-skill-name">{skill.name}</div>
                      {skill.description ? (
                        <div className="ws-skill-desc">{skill.description}</div>
                      ) : null}
                    </div>
                    <button
                      type="button"
                      className={`composer-pill-btn${skill.isEnabled ? " primary" : ""}`}
                      onClick={() =>
                        void ipcClient
                          .invoke("workspace.toggleSkill", { name: skill.name })
                          .catch(() => {})
                      }
                    >
                      {skill.isEnabled ? "On" : "Off"}
                    </button>
                  </div>
                ))}
              </div>
            </div>
          ) : state.activeTabKind === "changes" ? (
            <div className="ws-changes-panel">
              {state.changes && state.changes.files.length > 0 ? (
                <>
                  <div className="ws-changes-header">
                    <span>{state.changes.headline}</span>
                    <span className="ws-changes-stats">
                      <span className="diff-add">{state.changes.addedText}</span>{" "}
                      <span className="diff-del">{state.changes.removedText}</span>
                    </span>
                  </div>
                  <div className="ws-changes-files">
                    {state.changes.files.map((f) => (
                      <button
                        key={f.path}
                        type="button"
                        className={`ws-change-row${
                          selectedChangedFile?.path === f.path ? " is-active" : ""
                        }`}
                        onClick={() =>
                          void ipcClient
                            .invoke("workspace.selectChangedFile", { path: f.path })
                            .catch(() => {})
                        }
                      >
                        <span className="ws-change-path">{f.path}</span>
                        <span className="ws-changes-stats">
                          +{f.added} -{f.removed}
                        </span>
                      </button>
                    ))}
                  </div>
                  {selectedChangedFile?.diffText ? (
                    <pre className="ws-diff-pre">{selectedChangedFile.diffText}</pre>
                  ) : null}
                </>
              ) : (
                <div className="nav-empty-text">No file changes in this turn</div>
              )}
            </div>
          ) : null}
        </div>
      ) : null}
    </div>
  );
}
