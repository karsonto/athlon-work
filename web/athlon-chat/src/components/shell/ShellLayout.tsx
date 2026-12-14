import { useRef, type CSSProperties, type PointerEvent, type ReactNode } from "react";
import {
  NAVIGATION_SIDEBAR_BOUNDS,
  SPLITTER_THICKNESS,
  WORKSPACE_PANE_BOUNDS,
  clampSidebarWidth,
  clampWorkspaceWidth,
} from "../../state/layoutStore";

export interface ShellLayoutProps {
  sidebar: ReactNode;
  chat: ReactNode;
  workspace: ReactNode;
  sidebarVisible: boolean;
  sidebarWidth: number;
  /** False in sidebar-only mode (a native WPF page is shown next to the sidebar). */
  chatVisible: boolean;
  workspaceVisible: boolean;
  workspaceWidth: number;
  /** Workspace takes the whole area right of the sidebar; the chat column is hidden. */
  workspaceMaximized?: boolean;
  onSidebarWidthChange: (width: number) => void;
  onWorkspaceWidthChange: (width: number) => void;
  /** Fired once when a drag ends, so the host can persist the final width. */
  onSidebarResizeEnd?: (width: number) => void;
  onWorkspaceResizeEnd?: (width: number) => void;
}

/**
 * Single-page shell: navigation sidebar | chat column | workspace pane.
 * Hidden panes collapse to zero width, and splitters only render next to visible panes.
 */
export function ShellLayout(props: ShellLayoutProps) {
  const {
    sidebar,
    chat,
    workspace,
    sidebarVisible,
    sidebarWidth,
    chatVisible,
    workspaceVisible,
    workspaceWidth,
    workspaceMaximized = false,
  } = props;

  const showWorkspace = workspaceVisible;
  const maximized = workspaceMaximized && showWorkspace;
  // When only the sidebar is shown (native WPF page on the right), it must fill the WebView:
  // the host already sized the left column to sidebarWidth, so using a fixed px + splitter
  // would overflow by SPLITTER_THICKNESS.
  const sidebarOnly = sidebarVisible && !chatVisible && !showWorkspace;
  const sidebarCol = !sidebarVisible ? "0px" : sidebarOnly ? "minmax(0, 1fr)" : `${sidebarWidth}px`;
  const chatCol = chatVisible ? (maximized ? "0px" : "minmax(0, 1fr)") : "0px";
  const workspaceCol = !showWorkspace
    ? "0px"
    : maximized
      ? "minmax(0, 1fr)"
      : `${workspaceWidth}px`;
  const sidebarSplitterVisible = sidebarVisible && !sidebarOnly;
  const chatSplitterVisible = chatVisible && showWorkspace && !maximized;

  const style: CSSProperties = {
    gridTemplateColumns: [
      sidebarCol,
      sidebarSplitterVisible ? `${SPLITTER_THICKNESS}px` : "0px",
      chatCol,
      chatSplitterVisible ? `${SPLITTER_THICKNESS}px` : "0px",
      workspaceCol,
    ].join(" "),
  };

  return (
    <div className="shell-layout" style={style} data-testid="shell-layout" data-maximized={maximized}>
      <div className="shell-pane shell-pane-sidebar" aria-hidden={!sidebarVisible}>
        {sidebarVisible ? sidebar : null}
      </div>
      {sidebarSplitterVisible ? (
        <Splitter
          label="Resize sidebar"
          value={sidebarWidth}
          direction="sidebar"
          onChange={props.onSidebarWidthChange}
          onEnd={props.onSidebarResizeEnd}
        />
      ) : (
        <span className="shell-splitter-spacer" />
      )}
      <div className="shell-pane shell-pane-chat" aria-hidden={!chatVisible || maximized}>
        {chatVisible && !maximized ? chat : null}
      </div>
      {chatSplitterVisible ? (
        <Splitter
          label="Resize workspace"
          value={workspaceWidth}
          direction="workspace"
          onChange={props.onWorkspaceWidthChange}
          onEnd={props.onWorkspaceResizeEnd}
        />
      ) : (
        <span className="shell-splitter-spacer" />
      )}
      <div className="shell-pane shell-pane-workspace" aria-hidden={!showWorkspace}>
        {showWorkspace ? workspace : null}
      </div>
    </div>
  );
}

interface SplitterProps {
  label: string;
  value: number;
  direction: "sidebar" | "workspace";
  onChange: (width: number) => void;
  onEnd?: (width: number) => void;
}

function Splitter({ label, value, direction, onChange, onEnd }: SplitterProps) {
  const dragRef = useRef<{ startX: number; startWidth: number; last: number } | null>(null);
  const isSidebar = direction === "sidebar";

  const clamp = (width: number) =>
    isSidebar ? clampSidebarWidth(width) : clampWorkspaceWidth(width);

  const onPointerDown = (event: PointerEvent<HTMLDivElement>) => {
    if (event.button !== 0) return;
    dragRef.current = { startX: event.clientX, startWidth: value, last: value };
    event.currentTarget.setPointerCapture?.(event.pointerId);
    event.preventDefault();
  };

  const onPointerMove = (event: PointerEvent<HTMLDivElement>) => {
    const drag = dragRef.current;
    if (!drag) return;
    // The sidebar grows to the right; the workspace grows to the left.
    const delta = event.clientX - drag.startX;
    const next = clamp(isSidebar ? drag.startWidth + delta : drag.startWidth - delta);
    if (next !== drag.last) {
      drag.last = next;
      onChange(next);
    }
  };

  const finish = (event: PointerEvent<HTMLDivElement>) => {
    const drag = dragRef.current;
    if (!drag) return;
    dragRef.current = null;
    event.currentTarget.releasePointerCapture?.(event.pointerId);
    onEnd?.(drag.last);
  };

  const bounds = isSidebar ? NAVIGATION_SIDEBAR_BOUNDS : WORKSPACE_PANE_BOUNDS;

  return (
    <div
      role="separator"
      aria-orientation="vertical"
      aria-label={label}
      aria-valuemin={bounds.min}
      aria-valuemax={bounds.max}
      aria-valuenow={value}
      className={`shell-splitter shell-splitter-${direction}`}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={finish}
      onPointerCancel={finish}
    />
  );
}
