export interface EditorTabItem {
  path: string;
  displayName: string;
  tabTitle: string;
  pathLabel: string;
  isDirty: boolean;
  isReadOnly: boolean;
  canPreview: boolean;
  isMarkdown: boolean;
  isHtml: boolean;
  viewMode: "code" | "preview";
}

export interface EditorActiveDocument {
  path: string;
  displayName: string;
  pathLabel: string;
  content: string;
  isDirty: boolean;
  isReadOnly: boolean;
  canPreview: boolean;
  isMarkdown: boolean;
  isHtml: boolean;
  viewMode: "code" | "preview";
}

export interface EditorStateSnapshot {
  hasOpenTabs: boolean;
  activePath: string | null;
  tabs: EditorTabItem[];
  active: EditorActiveDocument | null;
}

export const DEFAULT_EDITOR_STATE: EditorStateSnapshot = {
  hasOpenTabs: false,
  activePath: null,
  tabs: [],
  active: null,
};

type Listener = () => void;

class EditorStore {
  private state: EditorStateSnapshot = DEFAULT_EDITOR_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): EditorStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<EditorStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      tabs: incoming.tabs ?? this.state.tabs,
      active: incoming.active !== undefined ? incoming.active : this.state.active,
      activePath: incoming.activePath !== undefined ? incoming.activePath : this.state.activePath,
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_EDITOR_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const editorStore = new EditorStore();
