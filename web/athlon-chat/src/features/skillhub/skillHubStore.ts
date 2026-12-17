export interface SkillHubItem {
  id: string;
  englishName?: string;
  name?: string;
  description?: string;
  category?: string;
  position?: string;
  packageSize?: number;
  packageSha256?: string;
  commitSeq?: number;
  download?: string;
  availability?: "use" | "update" | "installed" | string;
  installed?: boolean;
}

export interface InstalledSkillItem {
  name: string;
  description?: string;
  directoryPath?: string;
  enabled?: boolean;
}

export interface SkillHubStateSnapshot {
  isLoading: boolean;
  error?: string | null;
  emptyMessage?: string;
  items: SkillHubItem[];
  installedItems: InstalledSkillItem[];
  installingIds: Record<string, "use" | "update">;
  uninstallingNames: Record<string, true>;
}

export const DEFAULT_SKILL_HUB_STATE: SkillHubStateSnapshot = {
  isLoading: false,
  error: null,
  emptyMessage: "",
  items: [],
  installedItems: [],
  installingIds: {},
  uninstallingNames: {},
};

type Listener = () => void;

class SkillHubStore {
  private state: SkillHubStateSnapshot = DEFAULT_SKILL_HUB_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): SkillHubStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<SkillHubStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      items: Array.isArray(incoming.items) ? incoming.items : this.state.items,
      installedItems: Array.isArray(incoming.installedItems)
        ? incoming.installedItems
        : this.state.installedItems,
      installingIds: this.state.installingIds,
      uninstallingNames: this.state.uninstallingNames,
    };
    this.emit();
  }

  setInstalling(id: string, mode: "use" | "update" | null): void {
    const next = { ...this.state.installingIds };
    if (mode) next[id] = mode;
    else delete next[id];
    this.state = { ...this.state, installingIds: next };
    this.emit();
  }

  setUninstalling(name: string, pending: boolean): void {
    const next = { ...this.state.uninstallingNames };
    if (pending) next[name] = true;
    else delete next[name];
    this.state = { ...this.state, uninstallingNames: next };
    this.emit();
  }

  /** Local merge that does not advance host patch version. */
  setInstalledItems(items: InstalledSkillItem[]): void {
    this.state = { ...this.state, installedItems: items };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_SKILL_HUB_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((l) => l());
  }
}

export const skillHubStore = new SkillHubStore();
