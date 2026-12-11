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
  children: WorkspaceTreeNode[];
}

export interface WorkspaceSkillItem {
  name: string;
  description: string;
  directoryPath: string;
  isEnabled: boolean;
}

export interface WorkspaceChangedFile {
  path: string;
  added: number;
  removed: number;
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
}

export interface WorkspaceStateSnapshot {
  enabled: boolean;
  isEmpty: boolean;
  isMaximized: boolean;
  canMaximize: boolean;
  isNativeHosted: boolean;
  activeTabId?: string | null;
  activeTabKind?: string | null;
  labels: WorkspaceLabels;
  tabs: WorkspaceTabItem[];
  files: WorkspaceTreeNode[];
  skills: WorkspaceSkillItem[];
  changes: WorkspaceChangesState | null;
}

const DEFAULT_WORKSPACE_STATE: WorkspaceStateSnapshot = {
  enabled: false,
  isEmpty: true,
  isMaximized: false,
  canMaximize: false,
  isNativeHosted: false,
  activeTabId: null,
  activeTabKind: null,
  labels: {
    files: "Files",
    skills: "Skills",
    changes: "Changes",
    browser: "Browser",
    terminal: "Terminal",
    computerUse: "Computer Use",
  },
  tabs: [],
  files: [],
  skills: [],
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
    this.state = {
      ...this.state,
      ...incoming,
      labels: {
        ...this.state.labels,
        ...(incoming.labels || {}),
      },
      enabled: incoming.enabled ?? true,
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_WORKSPACE_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const workspaceStore = new WorkspaceStore();
export { WorkspaceStore, DEFAULT_WORKSPACE_STATE };
