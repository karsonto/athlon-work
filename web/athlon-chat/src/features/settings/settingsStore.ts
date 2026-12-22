export interface SettingsStateSnapshot {
  settingsStatus?: string;
  language?: string;
  terminalShell?: string;
  fontSize?: number;
  fontSizeMin?: number;
  fontSizeMax?: number;
  /** When true, running commands / file writes auto-expand with live output. */
  autoExpandRunningTools?: boolean;
  languageOptions?: Array<{ value: string; label: string }>;
  terminalShellOptions?: Array<{ value: string; label: string }>;
  profileBackendOptions?: Array<{ value: string; label: string; disabled?: boolean }>;
  model?: Record<string, unknown>;
  knowledge?: Record<string, unknown>;
  tts?: Record<string, unknown>;
  memory?: Record<string, unknown>;
  profile?: Record<string, unknown>;
  contextCompaction?: Record<string, unknown>;
  mcpSearch?: Record<string, unknown>;
  trainingData?: Record<string, unknown>;
  computerUse?: Record<string, unknown>;
  about?: {
    productName?: string;
    version?: string;
    description?: string;
    contact?: string;
    logoUrl?: string;
  };
  secrets?: {
    model?: { hasStored?: boolean; revealed?: boolean; showMask?: boolean };
    embedding?: { hasStored?: boolean; revealed?: boolean; showMask?: boolean };
    tts?: { hasStored?: boolean; revealed?: boolean; showMask?: boolean };
  };
  [key: string]: unknown;
}

export const DEFAULT_SETTINGS_STATE: SettingsStateSnapshot = {};

type Listener = () => void;

class SettingsStore {
  private state: SettingsStateSnapshot = DEFAULT_SETTINGS_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): SettingsStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<SettingsStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = { ...this.state, ...stripSecretPlaintext(incoming) };
    this.emit();
  }

  /** Merge an explicit getState result without moving the host version backward. */
  mergeSnapshot(incoming: Partial<SettingsStateSnapshot>): void {
    this.state = { ...this.state, ...stripSecretPlaintext(incoming) };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_SETTINGS_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((l) => l());
  }
}

function stripSecretPlaintext(incoming: Partial<SettingsStateSnapshot>): Partial<SettingsStateSnapshot> {
  if (!incoming.secrets) return incoming;
  const secrets = { ...incoming.secrets };
  for (const key of ["model", "embedding", "tts"] as const) {
    const entry = secrets[key];
    if (!entry) continue;
    const copy = { ...entry } as { hasStored?: boolean; revealed?: boolean; showMask?: boolean; value?: string };
    delete copy.value;
    secrets[key] = copy;
  }
  return { ...incoming, secrets };
}

export const settingsStore = new SettingsStore();
