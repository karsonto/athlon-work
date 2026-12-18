import {
  useEffect,
  useRef,
  useState,
  useSyncExternalStore,
  type DragEvent as ReactDragEvent,
  type MouseEvent as ReactMouseEvent,
} from "react";
import { useNativeSlotReporter } from "../../protocol/nativeSlot";
import {
  ChevronDown,
  ChevronRight,
  Folder,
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
  type WorkspaceLabels,
  type WorkspaceStateSnapshot,
  type WorkspaceTreeNode,
} from "./workspaceStore";
import { ipcClient } from "../../protocol/ipc";
import { FileTypeIcon } from "./fileTypeIcon";

const LONG_MS = 10 * 60 * 1000;

type FileTreeMenuState = {
  x: number;
  y: number;
  node: WorkspaceTreeNode;
};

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

function canSendDroppedFiles(): boolean {
  const webview = window.chrome?.webview as { postMessageWithAdditionalObjects?: unknown } | undefined;
  return typeof webview?.postMessageWithAdditionalObjects === "function";
}

function FileTreeContextMenu({
  menu,
  labels,
  canAcceptRemoteUpload,
  onClose,
}: {
  menu: FileTreeMenuState;
  labels: WorkspaceLabels;
  canAcceptRemoteUpload: boolean;
  onClose: () => void;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const node = menu.node;
  const showDownload = Boolean(node.canDownload);
  const showUpload = canAcceptRemoteUpload && Boolean(node.isRemote) && !node.isPlaceholder;
  const showOpen = Boolean(node.canOpenInExplorer);
  const showDelete = Boolean(node.canDelete);

  useEffect(() => {
    const onPointerDown = (event: Event) => {
      if (ref.current && !ref.current.contains(event.target as Node)) {
        onClose();
      }
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose();
    };
    window.addEventListener("mousedown", onPointerDown);
    window.addEventListener("keydown", onKeyDown);
    return () => {
      window.removeEventListener("mousedown", onPointerDown);
      window.removeEventListener("keydown", onKeyDown);
    };
  }, [onClose]);

  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const pad = 8;
    let left = menu.x;
    let top = menu.y;
    if (left + rect.width > window.innerWidth - pad) {
      left = Math.max(pad, window.innerWidth - rect.width - pad);
    }
    if (top + rect.height > window.innerHeight - pad) {
      top = Math.max(pad, window.innerHeight - rect.height - pad);
    }
    el.style.left = `${left}px`;
    el.style.top = `${top}px`;
  }, [menu.x, menu.y]);

  if (!showDownload && !showUpload && !showOpen && !showDelete) {
    return null;
  }

  const run = (action: () => void) => {
    onClose();
    action();
  };

  return (
    <div
      ref={ref}
      className="ws-tree-context-menu"
      style={{ left: menu.x, top: menu.y }}
      role="menu"
    >
      {showDownload ? (
        <button
          type="button"
          className="composer-menu-item"
          role="menuitem"
          onClick={() =>
            run(() => {
              void ipcClient
                .invoke("workspace.downloadNode", { path: node.path }, LONG_MS)
                .catch(() => {});
            })
          }
        >
          <span>{labels.downloadToLocal ?? "Download to local…"}</span>
        </button>
      ) : null}
      {showUpload ? (
        <>
          <button
            type="button"
            className="composer-menu-item"
            role="menuitem"
            onClick={() =>
              run(() => {
                void ipcClient
                  .invoke(
                    "workspace.uploadFiles",
                    { path: node.path, isDirectory: node.isDirectory, mode: "files" },
                    LONG_MS
                  )
                  .catch(() => {});
              })
            }
          >
            <span>{labels.uploadFilesHere ?? "Upload files here…"}</span>
          </button>
          <button
            type="button"
            className="composer-menu-item"
            role="menuitem"
            onClick={() =>
              run(() => {
                void ipcClient
                  .invoke(
                    "workspace.uploadFiles",
                    { path: node.path, isDirectory: node.isDirectory, mode: "folder" },
                    LONG_MS
                  )
                  .catch(() => {});
              })
            }
          >
            <span>{labels.uploadFolderHere ?? "Upload folder here…"}</span>
          </button>
        </>
      ) : null}
      {showOpen ? (
        <button
          type="button"
          className="composer-menu-item"
          role="menuitem"
          onClick={() =>
            run(() => {
              void ipcClient.invoke("workspace.openInExplorer", { path: node.path }).catch(() => {});
            })
          }
        >
          <span>{labels.openInExplorer ?? "Open in Explorer"}</span>
        </button>
      ) : null}
      {showDelete ? (
        <button
          type="button"
          className="composer-menu-item"
          role="menuitem"
          onClick={() =>
            run(() => {
              void ipcClient.invoke("workspace.deleteNode", { path: node.path }).catch(() => {});
            })
          }
        >
          <span>{labels.deleteItem ?? "Delete"}</span>
        </button>
      ) : null}
    </div>
  );
}

function FileTreeBranch({
  nodes,
  depth,
  canAcceptRemoteUpload,
  dropTargetPath,
  onContextMenu,
  onDragEnterNode,
  onDragLeaveNode,
  onDropOnNode,
}: {
  nodes: WorkspaceTreeNode[];
  depth: number;
  canAcceptRemoteUpload: boolean;
  dropTargetPath: string | null;
  onContextMenu: (event: ReactMouseEvent, node: WorkspaceTreeNode) => void;
  onDragEnterNode: (node: WorkspaceTreeNode) => void;
  onDragLeaveNode: (node: WorkspaceTreeNode) => void;
  onDropOnNode: (event: ReactDragEvent, node: WorkspaceTreeNode) => void;
}) {
  return (
    <>
      {nodes.map((node, idx) => {
        const dropActive =
          canAcceptRemoteUpload &&
          Boolean(node.isRemote) &&
          !node.isPlaceholder &&
          dropTargetPath === node.path;
        return (
          <div key={`${node.path || node.name}-${idx}`} className="ws-tree-node">
            <button
              type="button"
              className={`ws-tree-row${dropActive ? " is-drop-target" : ""}`}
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
              onContextMenu={(e) => onContextMenu(e, node)}
              onDragEnter={(e) => {
                if (!canAcceptRemoteUpload || !node.isRemote || node.isPlaceholder) return;
                e.preventDefault();
                e.stopPropagation();
                onDragEnterNode(node);
              }}
              onDragOver={(e) => {
                if (!canAcceptRemoteUpload || !node.isRemote || node.isPlaceholder) return;
                e.preventDefault();
                e.dataTransfer.dropEffect = "copy";
              }}
              onDragLeave={(e) => {
                if (!canAcceptRemoteUpload || !node.isRemote || node.isPlaceholder) return;
                if (e.currentTarget.contains(e.relatedTarget as Node)) return;
                onDragLeaveNode(node);
              }}
              onDrop={(e) => onDropOnNode(e, node)}
            >
              {node.isDirectory ? (
                node.isExpanded ? (
                  <ChevronDown size={13} className="ws-tree-chevron" />
                ) : (
                  <ChevronRight size={13} className="ws-tree-chevron" />
                )
              ) : (
                <span className="ws-tree-spacer" />
              )}
              <FileTypeIcon
                name={node.name}
                isDirectory={node.isDirectory}
                isExpanded={node.isExpanded}
                isPlaceholder={node.isPlaceholder}
                iconKind={node.iconKind}
              />
              <span className="ws-tree-name">{node.name}</span>
            </button>
            {node.isDirectory && node.isExpanded && node.children.length > 0 ? (
              <FileTreeBranch
                nodes={node.children}
                depth={depth + 1}
                canAcceptRemoteUpload={canAcceptRemoteUpload}
                dropTargetPath={dropTargetPath}
                onContextMenu={onContextMenu}
                onDragEnterNode={onDragEnterNode}
                onDragLeaveNode={onDragLeaveNode}
                onDropOnNode={onDropOnNode}
              />
            ) : null}
          </div>
        );
      })}
    </>
  );
}

function DiffView({ text }: { text: string }) {
  if (!text) return null;
  const lines = text.split("\n");
  return (
    <div className="ws-diff-pane">
      <pre className="ws-diff-pre">
        {lines.map((line, i) => {
          let cls = "ws-diff-line";
          if (line.startsWith("+") && !line.startsWith("+++")) cls += " is-add";
          else if (line.startsWith("-") && !line.startsWith("---")) cls += " is-del";
          else if (line.startsWith("@@")) cls += " is-hunk";
          return (
            <span key={i} className={cls}>
              {line || " "}
              {"\n"}
            </span>
          );
        })}
      </pre>
    </div>
  );
}

function FilesPanel({ state }: { state: WorkspaceStateSnapshot }) {
  const [menu, setMenu] = useState<FileTreeMenuState | null>(null);
  const [dropTargetPath, setDropTargetPath] = useState<string | null>(null);
  const [draggingOver, setDraggingOver] = useState(false);
  const canAcceptRemoteUpload = Boolean(state.canAcceptRemoteUpload);

  if (!state.hasSessionWorkspace) {
    return (
      <div className="ws-empty-panel">
        <Folder size={28} className="ws-empty-icon" />
        <div className="ws-empty-title">{state.labels.noWorkspace ?? "No workspace"}</div>
        <div className="ws-empty-hint">
          {state.labels.filesEmptyHint ?? "Choose a folder to browse project files."}
        </div>
        <button
          type="button"
          className="ws-primary-btn"
          onClick={() => void ipcClient.invoke("workspace.configure").catch(() => {})}
        >
          {state.labels.chooseWorkspace ?? "Choose workspace"}
        </button>
      </div>
    );
  }

  if (state.files.length === 0) {
    return <div className="nav-empty-text">No workspace files</div>;
  }

  const openContextMenu = (event: ReactMouseEvent, node: WorkspaceTreeNode) => {
    event.preventDefault();
    event.stopPropagation();
    if (!node.path || node.isPlaceholder) return;
    setMenu({ x: event.clientX, y: event.clientY, node });
  };

  const uploadDroppedFiles = (files: File[], node: WorkspaceTreeNode) => {
    if (!canAcceptRemoteUpload || files.length === 0) return;
    const params = {
      path: node.path,
      isDirectory: node.isDirectory,
      mode: "files" as const,
    };
    if (canSendDroppedFiles()) {
      void ipcClient.invokeWithFiles("workspace.uploadFiles", files, params, LONG_MS).catch(() => {});
      return;
    }
    void ipcClient.invoke("workspace.uploadFiles", params, LONG_MS).catch(() => {});
  };

  return (
    <div
      className={`ws-files-panel${draggingOver && canAcceptRemoteUpload ? " is-drag-over" : ""}`}
      onDragEnter={(e) => {
        if (!canAcceptRemoteUpload) return;
        e.preventDefault();
        setDraggingOver(true);
      }}
      onDragOver={(e) => {
        if (!canAcceptRemoteUpload) return;
        e.preventDefault();
        e.dataTransfer.dropEffect = "copy";
      }}
      onDragLeave={(e) => {
        if (!canAcceptRemoteUpload) return;
        if (e.currentTarget.contains(e.relatedTarget as Node)) return;
        setDraggingOver(false);
        setDropTargetPath(null);
      }}
      onDrop={(e) => {
        if (!canAcceptRemoteUpload) return;
        e.preventDefault();
        setDraggingOver(false);
        setDropTargetPath(null);
        const files = Array.from(e.dataTransfer.files ?? []);
        const fallback = state.files[0];
        if (!fallback) return;
        uploadDroppedFiles(files, fallback);
      }}
    >
      {draggingOver && canAcceptRemoteUpload ? (
        <div className="ws-drop-hint">{state.labels.dropUploadHint ?? "Drop to upload"}</div>
      ) : null}
      <FileTreeBranch
        nodes={state.files}
        depth={0}
        canAcceptRemoteUpload={canAcceptRemoteUpload}
        dropTargetPath={dropTargetPath}
        onContextMenu={openContextMenu}
        onDragEnterNode={(node) => setDropTargetPath(node.path)}
        onDragLeaveNode={(node) => {
          setDropTargetPath((prev) => (prev === node.path ? null : prev));
        }}
        onDropOnNode={(e, node) => {
          if (!canAcceptRemoteUpload || !node.isRemote || node.isPlaceholder) return;
          e.preventDefault();
          e.stopPropagation();
          setDraggingOver(false);
          setDropTargetPath(null);
          uploadDroppedFiles(Array.from(e.dataTransfer.files ?? []), node);
        }}
      />
      {menu ? (
        <FileTreeContextMenu
          menu={menu}
          labels={state.labels}
          canAcceptRemoteUpload={canAcceptRemoteUpload}
          onClose={() => setMenu(null)}
        />
      ) : null}
    </div>
  );
}

function SkillsPanel({ state }: { state: WorkspaceStateSnapshot }) {
  const [skillQuery, setSkillQuery] = useState("");
  const [mcpQuery, setMcpQuery] = useState("");
  const section = state.skillsSection === "mcp" ? "mcp" : "skills";

  const filteredSkills = state.skills.filter((s) => {
    if (state.skillFilter === "enabled" && !s.isEnabled) return false;
    if (state.skillFilter === "disabled" && s.isEnabled) return false;
    const q = skillQuery.trim().toLowerCase();
    if (!q) return true;
    return s.name.toLowerCase().includes(q) || s.description.toLowerCase().includes(q);
  });

  const filteredMcp = state.mcpServers.filter((s) => {
    const q = mcpQuery.trim().toLowerCase();
    if (!q) return true;
    return s.name.toLowerCase().includes(q) || s.summary.toLowerCase().includes(q);
  });

  return (
    <div className="ws-skills-panel">
      <div className="ws-section-tabs">
        <button
          type="button"
          className={`ws-section-tab${section === "skills" ? " is-active" : ""}`}
          onClick={() =>
            void ipcClient.invoke("workspace.setSkillsSection", { section: "skills" }).catch(() => {})
          }
        >
          {state.labels.skillsSection ?? state.labels.skills}
        </button>
        <button
          type="button"
          className={`ws-section-tab${section === "mcp" ? " is-active" : ""}`}
          onClick={() =>
            void ipcClient.invoke("workspace.setSkillsSection", { section: "mcp" }).catch(() => {})
          }
        >
          {state.labels.mcpSection ?? "MCP"}
        </button>
      </div>

      {section === "skills" ? (
        <>
          <div className="ws-filter-row">
            {(
              [
                ["all", state.labels.skillFilterAll ?? "All"],
                ["enabled", state.labels.skillFilterEnabled ?? "On"],
                ["disabled", state.labels.skillFilterDisabled ?? "Off"],
              ] as const
            ).map(([mode, label]) => (
              <button
                key={mode}
                type="button"
                className={`ws-filter-chip${state.skillFilter === mode ? " is-active" : ""}`}
                onClick={() =>
                  void ipcClient.invoke("workspace.setSkillFilter", { mode }).catch(() => {})
                }
              >
                {label}
              </button>
            ))}
          </div>
          <input
            type="text"
            className="ws-search-input"
            placeholder={state.labels.filterSkills ?? "Filter skills..."}
            value={skillQuery}
            onChange={(e) => setSkillQuery(e.target.value)}
          />
          <div className="ws-skills-list">
            {filteredSkills.length === 0 ? (
              <div className="ws-empty-actions">
                <div className="nav-empty-text">No skills match</div>
                <button
                  type="button"
                  className="ws-link-btn"
                  onClick={() => void ipcClient.invoke("workspace.navigateSkillHub").catch(() => {})}
                >
                  {state.labels.openSkillHub ?? "Open Skill Hub"}
                </button>
                <button
                  type="button"
                  className="ws-link-btn"
                  onClick={() => void ipcClient.invoke("workspace.openSkillsFolder").catch(() => {})}
                >
                  {state.labels.openSkillsFolder ?? "Open skills folder"}
                </button>
              </div>
            ) : (
              filteredSkills.map((skill) => (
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
                    aria-pressed={skill.isEnabled}
                    onClick={() =>
                      void ipcClient
                        .invoke("workspace.toggleSkill", { name: skill.name })
                        .catch(() => {})
                    }
                  >
                    {skill.isEnabled
                      ? state.labels.skillOn ?? "On"
                      : state.labels.skillOff ?? "Off"}
                  </button>
                </div>
              ))
            )}
          </div>
        </>
      ) : (
        <>
          <input
            type="text"
            className="ws-search-input"
            placeholder={state.labels.filterMcp ?? "Filter MCP servers..."}
            value={mcpQuery}
            onChange={(e) => setMcpQuery(e.target.value)}
          />
          <div className="ws-skills-list">
            {filteredMcp.length === 0 ? (
              <div className="nav-empty-text">No MCP servers</div>
            ) : (
              filteredMcp.map((server) => (
                <div
                  key={server.name}
                  className={`ws-mcp-card${server.isError ? " is-error" : ""}${
                    server.isHealthy ? " is-healthy" : ""
                  }`}
                >
                  <div className="ws-skill-info">
                    <div className="ws-skill-name">{server.name}</div>
                    <div className="ws-skill-desc">{server.summary}</div>
                    {server.isExpanded && server.tools.length > 0 ? (
                      <ul className="ws-mcp-tools">
                        {server.tools.map((t) => (
                          <li key={t}>{t}</li>
                        ))}
                      </ul>
                    ) : null}
                  </div>
                  <button
                    type="button"
                    className={`composer-pill-btn${server.enabled ? " primary" : ""}`}
                    aria-pressed={server.enabled}
                    onClick={() =>
                      void ipcClient
                        .invoke("workspace.activateMcp", { name: server.name })
                        .catch(() => {})
                    }
                  >
                    {server.enabled
                      ? state.labels.skillOn ?? "On"
                      : state.labels.skillOff ?? "Off"}
                  </button>
                </div>
              ))
            )}
          </div>
        </>
      )}
    </div>
  );
}

function ChangesPanel({ state }: { state: WorkspaceStateSnapshot }) {
  const selectedChangedFile =
    state.changes?.files.find((f) => f.path === state.changes?.selectedPath) ||
    state.changes?.files[0] ||
    null;

  if (!state.changes || state.changes.files.length === 0) {
    return (
      <div className="ws-empty-panel">
        <GitBranch size={28} className="ws-empty-icon" />
        <div className="ws-empty-title">{state.labels.noChanges ?? "No file changes"}</div>
        <div className="ws-empty-hint">
          {state.labels.noChangesHint ?? "Changes from the latest turn will appear here."}
        </div>
      </div>
    );
  }

  return (
    <div className="ws-changes-panel">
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
            className={`ws-change-row${selectedChangedFile?.path === f.path ? " is-active" : ""}`}
            onClick={() =>
              void ipcClient.invoke("workspace.selectChangedFile", { path: f.path }).catch(() => {})
            }
          >
            <span className="ws-change-path">{f.path}</span>
            <span className="ws-changes-stats">
              +{f.added} -{f.removed}
            </span>
          </button>
        ))}
      </div>
      {selectedChangedFile ? <DiffView text={selectedChangedFile.diffText} /> : null}
    </div>
  );
}

/**
 * Workspace panels for Files / Skills / Changes.
 * Production host passes contentOnly — WPF owns tab chrome; do not render a second tab strip.
 */
export function WorkspacePane({ contentOnly = false }: { contentOnly?: boolean } = {}) {
  const state = useSyncExternalStore(
    workspaceStore.subscribe,
    workspaceStore.getSnapshot,
    workspaceStore.getSnapshot
  );
  const [addOpen, setAddOpen] = useState(false);
  const nativeSlotRef = useRef<HTMLDivElement>(null);
  const hideChrome = contentOnly || state.contentOnly;
  useNativeSlotReporter(nativeSlotRef, state.isNativeHosted && !addOpen && !hideChrome);

  useEffect(() => {
    // mergeSnapshot — never bump version with Date.now() or host expand patches are ignored.
    void ipcClient
      .invoke<Partial<WorkspaceStateSnapshot>>("workspace.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          workspaceStore.mergeSnapshot({
            ...snap,
            ...(contentOnly ? { contentOnly: true } : {}),
          });
        } else if (contentOnly) {
          workspaceStore.mergeSnapshot({ contentOnly: true });
        }
      })
      .catch(() => {
        if (contentOnly) {
          workspaceStore.mergeSnapshot({ contentOnly: true });
        }
      });
  }, [contentOnly]);

  const openKind = (kind: string) => {
    setAddOpen(false);
    void ipcClient.invoke("workspace.openTab", { kind }).catch(() => {});
  };

  // WPF-hosted content-only: no tab chrome; nothing to paint for empty / native tabs.
  if (hideChrome) {
    if (state.isEmpty || state.isNativeHosted) {
      return <div className="ws-pane ws-pane-content-only" />;
    }

    return (
      <div className="ws-pane ws-pane-content-only">
        <div className="ws-content">
          {state.activeTabKind === "files" ? <FilesPanel state={state} /> : null}
          {state.activeTabKind === "skills" ? <SkillsPanel state={state} /> : null}
          {state.activeTabKind === "changes" ? <ChangesPanel state={state} /> : null}
        </div>
      </div>
    );
  }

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
                    className={`composer-menu-item${state.computerUseActive ? " is-active" : ""}`}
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
              <button type="button" className="ws-launcher-card" onClick={() => openKind("terminal")}>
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
                className={`ws-launcher-card${state.computerUseActive ? " is-active" : ""}`}
                onClick={() => openKind("computeruse")}
              >
                <Monitor size={18} />
                <span>{state.labels.computerUse}</span>
              </button>
            </div>
          ) : state.activeTabKind === "files" ? (
            <FilesPanel state={state} />
          ) : state.activeTabKind === "skills" ? (
            <SkillsPanel state={state} />
          ) : state.activeTabKind === "changes" ? (
            <ChangesPanel state={state} />
          ) : null}
        </div>
      ) : null}
    </div>
  );
}
