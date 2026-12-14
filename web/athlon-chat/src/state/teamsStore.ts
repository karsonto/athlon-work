export interface TeamListItem {
  id: string;
  name: string;
  meta?: string;
  isSelected?: boolean;
}

export interface TeamCapChip {
  text: string;
  isOn?: boolean;
}

export interface TeamMemberItem {
  id: string;
  displayName: string;
  subtitle?: string;
  roleLabel?: string;
  initials?: string;
  isLeader?: boolean;
  isSelected?: boolean;
  caps?: TeamCapChip[];
}

export interface CapabilityOption {
  id: string;
  label?: string;
  isChecked?: boolean;
  isEnabled?: boolean;
}

export interface OrgPreviewWorker {
  name: string;
}

export type CapabilityKind = "tools" | "skills" | "mcp" | "kb";

export interface TeamsStateSnapshot {
  teamsEnabled: boolean;
  enabledBadgeText: string;
  statusMessage: string;
  isBusy: boolean;
  hasSelectedTeam: boolean;
  selectedTeamId: string;
  editingTeamName: string;
  editingTeamDescription: string;
  editingMaxParallelWorkers: number;
  selectedMemberId: string;
  editingMemberName: string;
  editingMemberAgentMd: string;
  editingMemberDescription: string;
  selectedMemberRole: string;
  selectedMemberIsLeader: boolean;
  isWorkerCapabilitiesEditable: boolean;
  isLeaderCapabilitiesLocked: boolean;
  canDeleteSelectedWorker: boolean;
  activeCapabilityTab: string;
  previewLeaderName: string;
  teams: TeamListItem[];
  members: TeamMemberItem[];
  toolOptions: CapabilityOption[];
  skillOptions: CapabilityOption[];
  mcpOptions: CapabilityOption[];
  knowledgeOptions: CapabilityOption[];
  previewWorkers: OrgPreviewWorker[];
}

export const DEFAULT_TEAMS_STATE: TeamsStateSnapshot = {
  teamsEnabled: false,
  enabledBadgeText: "",
  statusMessage: "",
  isBusy: false,
  hasSelectedTeam: false,
  selectedTeamId: "",
  editingTeamName: "",
  editingTeamDescription: "",
  editingMaxParallelWorkers: 1,
  selectedMemberId: "",
  editingMemberName: "",
  editingMemberAgentMd: "",
  editingMemberDescription: "",
  selectedMemberRole: "",
  selectedMemberIsLeader: false,
  isWorkerCapabilitiesEditable: false,
  isLeaderCapabilitiesLocked: false,
  canDeleteSelectedWorker: false,
  activeCapabilityTab: "tools",
  previewLeaderName: "Leader",
  teams: [],
  members: [],
  toolOptions: [],
  skillOptions: [],
  mcpOptions: [],
  knowledgeOptions: [],
  previewWorkers: [],
};

type Listener = () => void;

const OPTION_KEY: Record<CapabilityKind, keyof TeamsStateSnapshot> = {
  tools: "toolOptions",
  skills: "skillOptions",
  mcp: "mcpOptions",
  kb: "knowledgeOptions",
};

class TeamsStore {
  private state: TeamsStateSnapshot = DEFAULT_TEAMS_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): TeamsStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<TeamsStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      teams: Array.isArray(incoming.teams) ? incoming.teams : this.state.teams,
      members: Array.isArray(incoming.members) ? incoming.members : this.state.members,
      toolOptions: Array.isArray(incoming.toolOptions) ? incoming.toolOptions : this.state.toolOptions,
      skillOptions: Array.isArray(incoming.skillOptions) ? incoming.skillOptions : this.state.skillOptions,
      mcpOptions: Array.isArray(incoming.mcpOptions) ? incoming.mcpOptions : this.state.mcpOptions,
      knowledgeOptions: Array.isArray(incoming.knowledgeOptions)
        ? incoming.knowledgeOptions
        : this.state.knowledgeOptions,
      previewWorkers: Array.isArray(incoming.previewWorkers)
        ? incoming.previewWorkers
        : this.state.previewWorkers,
    };
    this.emit();
  }

  setEnabledLocal(enabled: boolean): void {
    this.state = {
      ...this.state,
      teamsEnabled: enabled,
      enabledBadgeText: enabled ? "已启用" : "未启用",
    };
    this.emit();
  }

  setCapabilityChecked(kind: CapabilityKind, id: string, checked: boolean): void {
    const key = OPTION_KEY[kind];
    const current = this.state[key];
    if (!Array.isArray(current)) return;
    const next = (current as CapabilityOption[]).map((option) =>
      option.id === id ? { ...option, isChecked: checked } : option
    );
    this.state = { ...this.state, [key]: next };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_TEAMS_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const teamsStore = new TeamsStore();
