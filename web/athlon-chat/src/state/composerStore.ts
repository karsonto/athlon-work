export interface ComposerMenuOption {
  id: string;
  label: string;
  subtitle?: string;
  selected?: boolean;
  disabled?: boolean;
  isDivider?: boolean;
  kind?: string;
}

export interface PendingImageItem {
  id: string;
  index?: number;
  fileName: string;
  dataUrl: string;
}

export interface PendingDocumentItem {
  filePath: string;
  fileName: string;
  extension: string;
}

export interface KnowledgeCollectionOption {
  id: string;
  name: string;
  selected: boolean;
  metaText?: string;
}

export interface SessionTaskItem {
  id: string;
  title: string;
  status: string;
}

export interface TeamOption {
  id: string;
  name: string;
  description?: string;
}

export interface QueuedTurnItem {
  queueId: string;
  text: string;
  imageCount: number;
  images: PendingImageItem[];
}

export interface DebugBarState {
  visible: boolean;
  statusText?: string;
  canReproduced?: boolean;
  canStartFix?: boolean;
  canReanalyze?: boolean;
  canMarkFixed?: boolean;
  canNotFixed?: boolean;
}

export interface PlanBarState {
  visible: boolean;
  title?: string;
  statusText?: string;
  canBuild?: boolean;
  canRevise?: boolean;
  isRevising?: boolean;
}

export interface QuestionOptionState {
  id: string;
  label: string;
  selected?: boolean;
}

export interface QuestionItemState {
  id: string;
  prompt: string;
  allowMultiple?: boolean;
  options: QuestionOptionState[];
}

export interface QuestionBarState {
  visible: boolean;
  showFreeText?: boolean;
  questions: QuestionItemState[];
}

export interface ContextMeterCategory {
  id: string;
  label: string;
  tokensLabel: string;
  tokens: number;
  share: number;
  color: string;
}

export interface ContextMeterState {
  visible: boolean;
  percent: number;
  label: string;
  tooltip: string;
  usedTokens: number;
  maxTokens: number;
  canCompact: boolean;
  canClear?: boolean;
  compactLabel?: string;
  clearLabel?: string;
  title?: string;
  breakdownNote?: string;
  isCompacting?: boolean;
  compactingLabel?: string;
  isWarning?: boolean;
  isCritical?: boolean;
  categories?: ContextMeterCategory[];
}

export interface AtCompletionItem {
  kind: string;
  displayText: string;
  insertText: string;
  detail?: string;
  badge?: string;
}

export interface ComposerStateSnapshot {
  enabled: boolean;
  sessionId: string;
  currentSessionTitle: string;
  isNavigationSidebarVisible: boolean;
  isContextSidebarVisible: boolean;
  isDarkTheme: boolean;
  themeToggleTooltip: string;
  contextSidebarToggleTooltip: string;
  navigationSidebarToggleTooltip: string;
  localModelStatus: string;
  modelName: string;
  sessionUsageLine: string;
  logsPath: string;
  hasChatMessages: boolean;
  isLoadingSession: boolean;
  isWorkspaceMaximized: boolean;
  welcomeTitle: string;
  welcomeDescription: string;
  placeholder: string;
  composerText: string;
  composerTextVersion: number;
  statusText: string;
  isStatusVisible: boolean;
  runOnDisplayName: string;
  toolAccessDisplayName: string;
  selectedMode: "Agent" | "Plan" | "Debug" | "Teams" | "Ask" | string;
  modeTooltip: string;
  availableTeams: TeamOption[];
  selectedTeamId: string | null;
  tasks: SessionTaskItem[];
  showTaskPanel: boolean;
  isReadingAttachments: boolean;
  isCompacting: boolean;
  isBusy: boolean;
  isStopVisible: boolean;
  isSpeechListening: boolean;
  isSpeechAvailable: boolean;
  sendButtonTooltip: string;
  canSend: boolean;
  pendingImages: PendingImageItem[];
  pendingDocuments: PendingDocumentItem[];
  knowledgeCollections: KnowledgeCollectionOption[];
  queuedTurns: QueuedTurnItem[];
  contextMeter: ContextMeterState;
  debugBar: DebugBarState;
  planBar: PlanBarState;
  questionBar: QuestionBarState;
}

const DEFAULT_COMPOSER_STATE: ComposerStateSnapshot = {
  enabled: false,
  sessionId: "",
  currentSessionTitle: "",
  isNavigationSidebarVisible: true,
  isContextSidebarVisible: false,
  isDarkTheme: true,
  themeToggleTooltip: "",
  contextSidebarToggleTooltip: "",
  navigationSidebarToggleTooltip: "",
  localModelStatus: "",
  modelName: "",
  sessionUsageLine: "",
  logsPath: "",
  hasChatMessages: false,
  isLoadingSession: false,
  isWorkspaceMaximized: false,
  welcomeTitle: "",
  welcomeDescription: "",
  placeholder: "",
  composerText: "",
  composerTextVersion: 0,
  statusText: "",
  isStatusVisible: false,
  runOnDisplayName: "",
  toolAccessDisplayName: "",
  selectedMode: "Agent",
  modeTooltip: "",
  availableTeams: [],
  selectedTeamId: null,
  tasks: [],
  showTaskPanel: false,
  isReadingAttachments: false,
  isCompacting: false,
  isBusy: false,
  isStopVisible: false,
  isSpeechListening: false,
  isSpeechAvailable: false,
  sendButtonTooltip: "",
  canSend: false,
  pendingImages: [],
  pendingDocuments: [],
  knowledgeCollections: [],
  queuedTurns: [],
  contextMeter: {
    visible: false,
    percent: 0,
    label: "",
    tooltip: "",
    usedTokens: 0,
    maxTokens: 0,
    canCompact: false,
    canClear: false,
    categories: [],
  },
  debugBar: { visible: false },
  planBar: { visible: false },
  questionBar: { visible: false, questions: [] },
};

type Listener = () => void;

class ComposerStore {
  private state: ComposerStateSnapshot = DEFAULT_COMPOSER_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): ComposerStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<ComposerStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      enabled: incoming.enabled ?? true,
    };
    this.emit();
  }

  setLocalText(text: string): void {
    if (this.state.composerText === text) return;
    this.state = {
      ...this.state,
      composerText: text,
      canSend:
        text.trim().length > 0 ||
        this.state.pendingImages.length > 0 ||
        this.state.pendingDocuments.length > 0,
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_COMPOSER_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const composerStore = new ComposerStore();
export { ComposerStore, DEFAULT_COMPOSER_STATE };
