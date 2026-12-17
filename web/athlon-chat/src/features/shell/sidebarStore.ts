export interface SidebarSessionItem {
  id: string;
  title: string;
  metaText: string;
  statusText: string;
  isActive: boolean;
  isRunning: boolean;
}

export interface SidebarRecordGroup {
  key: string;
  title: string;
  workspacePath: string;
  hasWorkspace: boolean;
  isRemote: boolean;
  isExpanded: boolean;
  hasRunningSessions: boolean;
  runningSessionCount: number;
  items: SidebarSessionItem[];
}

export interface SidebarQueuedTurn {
  queueId: string;
  text: string;
  previewText: string;
  imageCount: number;
}

export interface SidebarTaskItem {
  id: string;
  title: string;
  status: string;
}

export interface SidebarAccountInfo {
  isSsoUserVisible: boolean;
  avatarInitial: string;
  title: string;
  subtitle: string;
}

export interface SidebarUpdateInfo {
  visible: boolean;
  dialogVisible?: boolean;
  tooltip: string;
  isInstalling: boolean;
  label: string;
  installingLabel: string;
  currentVersion?: string;
  targetVersion?: string;
  status?: "available" | "downloading" | "ready" | "applying" | "failed" | string;
  progress?: number;
  statusMessage?: string;
  title?: string;
  subtitle?: string;
  skipLabel?: string;
  laterLabel?: string;
  restartLabel?: string;
  productName?: string;
}

export interface SidebarLabels {
  newAgent: string;
  newSessionTooltip: string;
  skillHub: string;
  noAgentRecords: string;
  more: string;
  knowledge: string;
  agentTeams: string;
  teams: string;
  athlonWeb: string;
  settings: string;
  settingsTooltip: string;
  logoutTooltip: string;
}

export interface SidebarStateSnapshot {
  enabled: boolean;
  isNavigationSidebarVisible: boolean;
  navigationSidebarToggleTooltip: string;
  isToolsNavExpanded: boolean;
  hasAgentRecords: boolean;
  labels: SidebarLabels;
  groups: SidebarRecordGroup[];
  queuedTurns: SidebarQueuedTurn[];
  showTaskPanel: boolean;
  tasks: SidebarTaskItem[];
  account: SidebarAccountInfo;
  update: SidebarUpdateInfo;
}

const DEFAULT_SIDEBAR_STATE: SidebarStateSnapshot = {
  enabled: false,
  isNavigationSidebarVisible: true,
  navigationSidebarToggleTooltip: "",
  isToolsNavExpanded: false,
  hasAgentRecords: false,
  labels: {
    newAgent: "New Agent",
    newSessionTooltip: "New session",
    skillHub: "SkillHub",
    noAgentRecords: "No conversations yet",
    more: "More",
    knowledge: "Knowledge",
    agentTeams: "Agent Teams",
    teams: "Lingshu Teams",
    athlonWeb: "Lingshu Web",
    settings: "Settings",
    settingsTooltip: "Settings",
    logoutTooltip: "Sign out",
  },
  groups: [],
  queuedTurns: [],
  showTaskPanel: false,
  tasks: [],
  account: {
    isSsoUserVisible: false,
    avatarInitial: "",
    title: "",
    subtitle: "",
  },
  update: {
    visible: false,
    dialogVisible: false,
    tooltip: "",
    isInstalling: false,
    label: "Update",
    installingLabel: "Updating…",
    currentVersion: "",
    targetVersion: "",
    status: "available",
    progress: 0,
    statusMessage: "",
    title: "",
    subtitle: "",
    skipLabel: "",
    laterLabel: "",
    restartLabel: "",
    productName: "",
  },
};

type Listener = () => void;

class SidebarStore {
  private state: SidebarStateSnapshot = DEFAULT_SIDEBAR_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): SidebarStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<SidebarStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      labels: {
        ...this.state.labels,
        ...(incoming.labels || {}),
      },
      account: {
        ...this.state.account,
        ...(incoming.account || {}),
      },
      update: {
        ...this.state.update,
        ...(incoming.update || {}),
      },
      enabled: incoming.enabled ?? true,
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_SIDEBAR_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const sidebarStore = new SidebarStore();
export { SidebarStore, DEFAULT_SIDEBAR_STATE };
