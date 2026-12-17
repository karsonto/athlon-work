export type CaptureBackgroundId =
  | "aurora"
  | "dusk"
  | "forest"
  | "ocean"
  | "sand"
  | "violet"
  | "ember"
  | "ink"
  | "snow"
  | "transparent";

export interface CaptureWindowState {
  open: boolean;
  capturing: boolean;
  pngBase64: string | null;
  width: number;
  height: number;
  error: string | null;
  backgroundId: CaptureBackgroundId;
  padding: number;
  shadow: boolean;
  privacy: boolean;
  zoom: number;
}

type Listener = () => void;

const DEFAULT_STATE: CaptureWindowState = {
  open: false,
  capturing: false,
  pngBase64: null,
  width: 0,
  height: 0,
  error: null,
  backgroundId: "aurora",
  padding: 64,
  shadow: true,
  privacy: true,
  zoom: 1,
};

class CaptureWindowStore {
  private state: CaptureWindowState = { ...DEFAULT_STATE };
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = (): CaptureWindowState => this.state;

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
      backgroundId: this.state.backgroundId,
      padding: this.state.padding,
      shadow: this.state.shadow,
      privacy: this.state.privacy,
    };
    this.emit();
  }

  setCapturing(capturing: boolean): void {
    this.state = { ...this.state, capturing, error: capturing ? null : this.state.error };
    this.emit();
  }

  setCapture(pngBase64: string, width: number, height: number): void {
    this.state = {
      ...this.state,
      capturing: false,
      pngBase64,
      width,
      height,
      error: null,
      open: true,
    };
    this.emit();
  }

  setError(error: string): void {
    this.state = { ...this.state, open: true, capturing: false, error };
    this.emit();
  }

  setBackground(backgroundId: CaptureBackgroundId): void {
    this.state = { ...this.state, backgroundId };
    this.emit();
  }

  setPadding(padding: number): void {
    this.state = { ...this.state, padding: Math.max(0, Math.min(160, Math.round(padding))) };
    this.emit();
  }

  setShadow(shadow: boolean): void {
    this.state = { ...this.state, shadow };
    this.emit();
  }

  setPrivacy(privacy: boolean): void {
    this.state = { ...this.state, privacy };
    this.emit();
  }

  setZoom(zoom: number): void {
    this.state = { ...this.state, zoom: Math.max(0.25, Math.min(3, zoom)) };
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

export const captureWindowStore = new CaptureWindowStore();
export { CaptureWindowStore, DEFAULT_STATE as DEFAULT_CAPTURE_WINDOW_STATE };

export const CAPTURE_BACKGROUNDS: Array<{
  id: CaptureBackgroundId;
  label: string;
  css: string;
}> = [
  {
    id: "aurora",
    label: "Aurora",
    css: "linear-gradient(145deg, #0f766e 0%, #1d4ed8 45%, #7c3aed 100%)",
  },
  {
    id: "dusk",
    label: "Dusk",
    css: "linear-gradient(160deg, #1e1b4b 0%, #9f1239 55%, #fb923c 100%)",
  },
  {
    id: "forest",
    label: "Forest",
    css: "linear-gradient(150deg, #052e16 0%, #166534 40%, #65a30d 100%)",
  },
  {
    id: "ocean",
    label: "Ocean",
    css: "linear-gradient(135deg, #0c4a6e 0%, #0284c7 50%, #67e8f9 100%)",
  },
  {
    id: "sand",
    label: "Sand",
    css: "linear-gradient(145deg, #78350f 0%, #d97706 45%, #fde68a 100%)",
  },
  {
    id: "violet",
    label: "Violet",
    css: "linear-gradient(140deg, #2e1065 0%, #7c3aed 50%, #e9d5ff 100%)",
  },
  {
    id: "ember",
    label: "Ember",
    css: "linear-gradient(150deg, #7c2d12 0%, #ea580c 50%, #fdba74 100%)",
  },
  {
    id: "ink",
    label: "Ink",
    css: "#09090b",
  },
  {
    id: "snow",
    label: "Snow",
    css: "#f4f4f5",
  },
  {
    id: "transparent",
    label: "Transparent",
    css: "transparent",
  },
];
