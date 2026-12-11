/**
 * Shell layout state for the unified single-WebView shell (sidebar | chat | workspace).
 * Widths use the same bounds as the desktop host (AppLayoutMetrics) so a value dragged in the
 * page is always accepted by the host when it is persisted.
 */
export const NAVIGATION_SIDEBAR_BOUNDS = { min: 180, max: 480, initial: 280 } as const;
export const WORKSPACE_PANE_BOUNDS = { min: 220, max: 960, initial: 320 } as const;
export const SPLITTER_THICKNESS = 6;

/**
 * "chat": the page owns sidebar | chat | workspace.
 * "sidebarOnly": a native WPF page (Settings etc.) is shown; the page only renders the sidebar,
 * which fills the left column of the host and is resized with its right-edge splitter.
 */
export type ShellMode = "chat" | "sidebarOnly";

export interface LayoutStateSnapshot {
  mode: ShellMode;
  sidebarVisible: boolean;
  sidebarWidth: number;
  workspaceVisible: boolean;
  workspaceWidth: number;
  workspaceMaximized: boolean;
}

export const DEFAULT_LAYOUT_STATE: LayoutStateSnapshot = {
  mode: "chat",
  sidebarVisible: true,
  sidebarWidth: NAVIGATION_SIDEBAR_BOUNDS.initial,
  workspaceVisible: true,
  workspaceWidth: WORKSPACE_PANE_BOUNDS.initial,
  workspaceMaximized: false,
};

export function clampSidebarWidth(width: number): number {
  return Math.min(
    NAVIGATION_SIDEBAR_BOUNDS.max,
    Math.max(NAVIGATION_SIDEBAR_BOUNDS.min, Math.round(width))
  );
}

export function clampWorkspaceWidth(width: number): number {
  return Math.min(WORKSPACE_PANE_BOUNDS.max, Math.max(WORKSPACE_PANE_BOUNDS.min, Math.round(width)));
}

type Listener = () => void;

class LayoutStore {
  private state: LayoutStateSnapshot = DEFAULT_LAYOUT_STATE;
  private version = 0;
  private listeners = new Set<Listener>();

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getSnapshot = (): LayoutStateSnapshot => this.state;

  applyPatch(version: number, incoming: Partial<LayoutStateSnapshot>): void {
    if (version < this.version) return;
    this.version = version;
    this.state = {
      ...this.state,
      ...incoming,
      sidebarWidth: clampSidebarWidth(incoming.sidebarWidth ?? this.state.sidebarWidth),
      workspaceWidth: clampWorkspaceWidth(incoming.workspaceWidth ?? this.state.workspaceWidth),
    };
    this.emit();
  }

  setSidebarWidth(width: number): void {
    const next = clampSidebarWidth(width);
    if (next === this.state.sidebarWidth) return;
    this.state = { ...this.state, sidebarWidth: next };
    this.emit();
  }

  setWorkspaceWidth(width: number): void {
    const next = clampWorkspaceWidth(width);
    if (next === this.state.workspaceWidth) return;
    this.state = { ...this.state, workspaceWidth: next };
    this.emit();
  }

  resetForTests(): void {
    this.state = DEFAULT_LAYOUT_STATE;
    this.version = 0;
    this.emit();
  }

  private emit(): void {
    this.listeners.forEach((listener) => listener());
  }
}

export const layoutStore = new LayoutStore();
