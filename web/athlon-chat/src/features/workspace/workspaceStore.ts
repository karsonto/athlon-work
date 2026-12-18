export interface WorkspaceTabItem {
  id: string;
  kind: "files" | "skills" | "browser" | "terminal" | "changes" | string;
  title: string;
  canClose: boolean;
}

export interface WorkspaceTreeNode {
  name: string;
  path: string;
  isDirectory: boolean;
  isPlaceholder: boolean;
  isExpanded: boolean;
  isRemote?: boolean;
  canDownload?: boolean;
  canOpenInExplorer?: boolean;
  canDelete?: boolean;
  /** Host WorkspaceFileIconKind (camel/lower); optional — client also resolves from name. */
  iconKind?: string | null;
  children: WorkspaceTreeNode[];
}

export interface WorkspaceSkillItem {
  name: string;
  description: string;
  directoryPath: string;
  isEnabled: boolean;
}

export interface WorkspaceMcpServer {
  name: string;
  enabled: boolean;
  summary: string;
  isHealthy: boolean;
  isWarning: boolean;
  isError: boolean;
  isExpanded: boolean;
  hasTools: boolean;
  tools: string[];
}

export interface WorkspaceChangedFile {
  path: string;
  name?: string;
  added: number;
  removed: number;
  hasDiff?: boolean;
  iconKind?: string | null;
  diffText: string;
}

export interface WorkspaceChangesState {
  headline: string;
  addedText: string;
  removedText: string;
  selectedPath?: string | null;
  files: WorkspaceChangedFile[];
}

export interface WorkspaceLabels {
  files: string;
  skills: string;
  changes: string;
  browser: string;
  terminal: string;
  computerUse: string;
  noWorkspace?: string;
  filesEmptyHint?: string;
  chooseWorkspace?: string;
  skillsSection?: string;
  mcpSection?: string;
  skillFilterAll?: string;
  skillFilterEnabled?: string;
  skillFilterDisabled?: string;
  openSkillHub?: string;
  openSkillsFolder?: string;
  skillOn?: string;
  skillOff?: string;
  filterSkills?: string;
  filterMcp?: string;
  noChanges?: string;
  noChangesHint?: string;
  downloadToLocal?: string;
  uploadFilesHere?: string;
  uploadFolderHere?: string;
  openInExplorer?: string;
  deleteItem?: string;
  dropUploadHint?: string;
}

export interface WorkspaceStateSnapshot {
  enabled: boolean;
  isEmpty: boolean;
  isMaximized: boolean;
  canMaximize: boolean;
  isNativeHosted: boolean;
  /** When true, WPF owns tab chrome — React only paints panel content. */
  contentOnly: boolean;
  /** Computer use toggle state; the entry turns green while the agent drives the desktop. */
  computerUseActive: boolean;
  hasSessionWorkspace: boolean;
  canAcceptRemoteUpload?: boolean;
  activeTabId?: string | null;
  activeTabKind?: string | null;
  skillsSection: "skills" | "mcp" | string;
  skillFilter: "all" | "enabled" | "disabled" | string;
  labels: WorkspaceLabels;
  tabs: WorkspaceTabItem[];
  files: WorkspaceTreeNode[];
  skills: WorkspaceSkillItem[];
  mcpServers: WorkspaceMcpServer[];
  changes: WorkspaceChangesState | null;
}

const DEFAULT_WORKSPACE_STATE: WorkspaceStateSnapshot = {
  enabled: false,
  isEmpty: true,
  isMaximized: false,
  canMaximize: false,
  isNativeHosted: false,
  contentOnly: true,
  computerUseActive: false,
  hasSessionWorkspace: false,
  canAcceptRemoteUpload: false,
  activeTabId: null,
  activeTabKind: null,
  skillsSection: "skills",
  skillFilter: "all",
  labels: {
    files: "Files",
    skills: "Skills",
    changes: "Changes",
    browser: "Browser",
    terminal: "Terminal",
    computerUse: "Computer Use",
    noWorkspace: "No workspace",
    filesEmptyHint: "Choose a folder to browse project files.",
    chooseWorkspace: "Choose workspace",
    skillsSection: "Skills",
    mcpSection: "MCP",
    skillFilterAll: "All",
    skillFilterEnabled: "On",
    skillFilterDisabled: "Off",
    openSkillHub: "Open Skill Hub",
    openSkillsFolder: "Open skills folder",
    skillOn: "On",
    skillOff: "Off",
    filterSkills: "Filter skills...",
    filterMcp: "Filter MCP servers...",
    noChanges: "No file changes",
    noChangesHint: "Changes from the latest turn will appear here.",
    downloadToLocal: "Download to local…",
    uploadFilesHere: "Upload files here…",
    uploadFolderHere: "Upload folder here…",
    openInExplorer: "Open in Explorer",
    deleteItem: "Delete",
    dropUploadHint: "Drop to upload to remote workspace",
  },
  tabs: [],
  files: [],
  skills: [],
  mcpServers: [],
  changes: null,
};

type Listener = () => void;

class WorkspaceStore {
  private state: WorkspaceStateSnapshot = DEFAULT_WORKSPACE_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): WorkspaceStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<WorkspaceStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.mergeSnapshot(incoming);
  }

  /** Merge getState / local flags without advancing version past host statePatch. */
  mergeSnapshot(incoming: Partial<WorkspaceStateSnapshot>): void {
    this.state = {
      ...this.state,
      ...incoming,
      labels: {
        ...this.state.labels,
        ...(incoming.labels || {}),
      },
      enabled: incoming.enabled ?? this.state.enabled ?? true,
      contentOnly: incoming.contentOnly ?? this.state.contentOnly,
      hasSessionWorkspace: incoming.hasSessionWorkspace ?? this.state.hasSessionWorkspace,
      canAcceptRemoteUpload:
        incoming.canAcceptRemoteUpload ?? this.state.canAcceptRemoteUpload ?? false,
      skillsSection: incoming.skillsSection ?? this.state.skillsSection,
      skillFilter: incoming.skillFilter ?? this.state.skillFilter,
      mcpServers: incoming.mcpServers ?? this.state.mcpServers,
      files: incoming.files ?? this.state.files,
      skills: incoming.skills ?? this.state.skills,
      changes: incoming.changes !== undefined ? incoming.changes : this.state.changes,
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = { ...DEFAULT_WORKSPACE_STATE, labels: { ...DEFAULT_WORKSPACE_STATE.labels } };
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const workspaceStore = new WorkspaceStore();
export { WorkspaceStore, DEFAULT_WORKSPACE_STATE };
