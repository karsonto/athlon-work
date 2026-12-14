export type RecordPhase = "idle" | "recording" | "paused";

export interface RecordWindowState {
  open: boolean;
  phase: RecordPhase;
  elapsedMs: number;
  error: string | null;
  privacy: boolean;
  /** Floating toolbar position (viewport coords). */
  x: number;
  y: number;
  hasRecording: boolean;
}

type Listener = () => void;

const DEFAULT_STATE: RecordWindowState = {
  open: false,
  phase: "idle",
  elapsedMs: 0,
  error: null,
  privacy: true,
  x: 24,
  y: 72,
  hasRecording: false,
};

class RecordWindowStore {
  private state: RecordWindowState = { ...DEFAULT_STATE };
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = (): RecordWindowState => this.state;

  open(): void {
    this.state = {
      ...this.state,
      open: true,
      error: null,
    };
    this.emit();
  }

  close(): void {
    this.state = {
      ...DEFAULT_STATE,
      privacy: this.state.privacy,
      x: this.state.x,
      y: this.state.y,
    };
    this.emit();
  }

  setPhase(phase: RecordPhase): void {
    this.state = {
      ...this.state,
      phase,
      error: null,
      hasRecording: phase !== "idle" ? true : this.state.hasRecording,
    };
    this.emit();
  }

  setElapsedMs(elapsedMs: number): void {
    this.state = { ...this.state, elapsedMs: Math.max(0, elapsedMs) };
    this.emit();
  }

  setHasRecording(hasRecording: boolean): void {
    this.state = { ...this.state, hasRecording };
    this.emit();
  }

  setError(error: string): void {
    this.state = { ...this.state, error, phase: "idle" };
    this.emit();
  }

  setPrivacy(privacy: boolean): void {
    this.state = { ...this.state, privacy };
    this.emit();
  }

  setPosition(x: number, y: number): void {
    this.state = {
      ...this.state,
      x: Math.round(x),
      y: Math.round(y),
    };
    this.emit();
  }

  resetForTests(): void {
    this.state = { ...DEFAULT_STATE };
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const recordWindowStore = new RecordWindowStore();
export { RecordWindowStore, DEFAULT_STATE as DEFAULT_RECORD_WINDOW_STATE };
