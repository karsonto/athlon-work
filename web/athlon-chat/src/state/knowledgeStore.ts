export interface KnowledgeTreeNode {
  id: string;
  name?: string;
  displayName?: string;
  metaText?: string;
  isModule?: boolean;
  moduleId?: string;
  documentId?: string;
  status?: string;
  children?: KnowledgeTreeNode[];
}

export interface KnowledgeModuleNode {
  id: string;
  name: string;
  description?: string;
  metaText?: string;
  documentCount?: number;
  chunkCount?: number;
  children?: KnowledgeTreeNode[];
}

export interface KnowledgeSelection {
  id: string;
  name: string;
  description?: string;
  moduleId?: string;
  status?: string;
  metaText?: string;
  documentCount?: number;
  chunkCount?: number;
  fileType?: string;
}

export interface KnowledgeOptions {
  ocrEnabled?: boolean;
  splitByPageEnabled?: boolean;
  graphEnabled?: boolean;
  entityTypesText?: string;
}

export interface KnowledgeStateSnapshot {
  isLoading?: boolean;
  isIndexing?: boolean;
  indexingProgress?: number;
  indexingProgressText?: string;
  statusText?: string;
  ocrEnabled?: boolean;
  splitByPageEnabled?: boolean;
  graphEnabled?: boolean;
  entityTypesText?: string;
  options?: KnowledgeOptions;
  moduleName?: string;
  moduleDescription?: string;
  documentPreview?: string;
  searchQuery?: string;
  searchResults?: string;
  hasModuleSelected?: boolean;
  canViewGraph?: boolean;
  canRebuildGraph?: boolean;
  selectedModuleId?: string | null;
  selectedDocumentId?: string | null;
  selectedModule?: KnowledgeSelection | null;
  selectedDocument?: KnowledgeSelection | null;
  modules?: KnowledgeModuleNode[];
  tree?: KnowledgeTreeNode[];
}

export const DEFAULT_KNOWLEDGE_STATE: KnowledgeStateSnapshot = {
  isLoading: false,
  isIndexing: false,
  indexingProgress: 0,
  indexingProgressText: "",
  statusText: "",
  hasModuleSelected: false,
  canViewGraph: false,
  canRebuildGraph: false,
  modules: [],
  tree: [],
  options: {},
};

type Listener = () => void;

class KnowledgeStore {
  private state: KnowledgeStateSnapshot = DEFAULT_KNOWLEDGE_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): KnowledgeStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<KnowledgeStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = mergeKnowledgeState(this.state, incoming);
    this.emit();
  }

  /** Optimistic UI update that does not advance the host snapshot version. */
  updateLocal(partial: Partial<KnowledgeStateSnapshot>): void {
    this.state = mergeKnowledgeState(this.state, partial);
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_KNOWLEDGE_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((l) => l());
  }
}

function mergeKnowledgeState(
  current: KnowledgeStateSnapshot,
  incoming: Partial<KnowledgeStateSnapshot>
): KnowledgeStateSnapshot {
  return {
    ...current,
    ...incoming,
    options: incoming.options ? { ...current.options, ...incoming.options } : current.options,
    modules: Array.isArray(incoming.modules) ? incoming.modules : current.modules,
    tree: Array.isArray(incoming.tree) ? incoming.tree : current.tree,
  };
}

export const knowledgeStore = new KnowledgeStore();
