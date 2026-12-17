import { describe, it, expect, vi } from "vitest";
import { render, fireEvent, screen } from "@testing-library/react";
import { ShellLayout, type ShellLayoutProps } from "../features/shell/ShellLayout";
import {
  clampSidebarWidth,
  clampWorkspaceWidth,
  layoutStore,
} from "../features/shell/layoutStore";

// jsdom does not implement PointerEvent; provide a minimal one so clientX/button/pointerId are kept.
if (typeof window.PointerEvent === "undefined") {
  class PointerEventPolyfill extends MouseEvent {
    pointerId: number;
    constructor(type: string, init: MouseEventInit & { pointerId?: number } = {}) {
      super(type, init);
      this.pointerId = init.pointerId ?? 0;
    }
  }
  (window as unknown as { PointerEvent: unknown }).PointerEvent = PointerEventPolyfill;
}

function baseProps(overrides: Partial<ShellLayoutProps> = {}): ShellLayoutProps {
  return {
    sidebar: <div>sidebar-body</div>,
    chat: <div>chat-body</div>,
    workspace: <div>workspace-body</div>,
    sidebarVisible: true,
    sidebarWidth: 280,
    chatVisible: true,
    workspaceVisible: true,
    workspaceWidth: 320,
    onSidebarWidthChange: vi.fn(),
    onWorkspaceWidthChange: vi.fn(),
    onSidebarResizeEnd: vi.fn(),
    onWorkspaceResizeEnd: vi.fn(),
    ...overrides,
  };
}

describe("ShellLayout", () => {
  it("renders sidebar, chat and workspace in one grid with splitters", () => {
    render(<ShellLayout {...baseProps()} />);
    const grid = screen.getByTestId("shell-layout");
    expect(grid.style.gridTemplateColumns).toBe("280px 6px minmax(0, 1fr) 6px 320px");
    expect(screen.getByText("sidebar-body")).toBeTruthy();
    expect(screen.getByText("chat-body")).toBeTruthy();
    expect(screen.getByText("workspace-body")).toBeTruthy();
    expect(screen.getAllByRole("separator")).toHaveLength(2);
  });

  it("collapses hidden panes to zero width and removes their content and splitters", () => {
    render(<ShellLayout {...baseProps({ sidebarVisible: false, workspaceVisible: false })} />);
    const grid = screen.getByTestId("shell-layout");
    expect(grid.style.gridTemplateColumns).toBe("0px 0px minmax(0, 1fr) 0px 0px");
    expect(screen.queryByText("sidebar-body")).toBeNull();
    expect(screen.queryByText("workspace-body")).toBeNull();
    expect(screen.getByText("chat-body")).toBeTruthy();
    expect(screen.queryAllByRole("separator")).toHaveLength(0);
  });

  it("drags the sidebar splitter to the right and clamps to the host bounds", () => {
    const props = baseProps();
    render(<ShellLayout {...props} />);
    const splitter = screen.getByLabelText("Resize sidebar");

    fireEvent.pointerDown(splitter, { button: 0, clientX: 100, pointerId: 1 });
    fireEvent.pointerMove(splitter, { clientX: 150, pointerId: 1 });
    expect(props.onSidebarWidthChange).toHaveBeenLastCalledWith(330);

    fireEvent.pointerMove(splitter, { clientX: 2000, pointerId: 1 });
    expect(props.onSidebarWidthChange).toHaveBeenLastCalledWith(480);

    fireEvent.pointerUp(splitter, { pointerId: 1 });
    expect(props.onSidebarResizeEnd).toHaveBeenCalledWith(480);
  });

  it("drags the workspace splitter to the left (grows the pane)", () => {
    const props = baseProps();
    render(<ShellLayout {...props} />);
    const splitter = screen.getByLabelText("Resize workspace");

    fireEvent.pointerDown(splitter, { button: 0, clientX: 500, pointerId: 2 });
    fireEvent.pointerMove(splitter, { clientX: 400, pointerId: 2 });
    expect(props.onWorkspaceWidthChange).toHaveBeenLastCalledWith(420);

    fireEvent.pointerMove(splitter, { clientX: 5000, pointerId: 2 });
    expect(props.onWorkspaceWidthChange).toHaveBeenLastCalledWith(220);

    fireEvent.pointerUp(splitter, { pointerId: 2 });
    expect(props.onWorkspaceResizeEnd).toHaveBeenCalledWith(220);
  });

  it("does not emit width changes when the pointer moves without a drag", () => {
    const props = baseProps();
    render(<ShellLayout {...props} />);
    fireEvent.pointerMove(screen.getByLabelText("Resize sidebar"), { clientX: 300, pointerId: 3 });
    expect(props.onSidebarWidthChange).not.toHaveBeenCalled();
  });
});

describe("ShellLayout modes", () => {
  it("sidebar-only mode fills the WebView with the sidebar (no in-page splitter)", () => {
    render(<ShellLayout {...baseProps({ chatVisible: false, workspaceVisible: false })} />);
    const grid = screen.getByTestId("shell-layout");
    expect(grid.style.gridTemplateColumns).toBe("minmax(0, 1fr) 0px 0px 0px 0px");
    expect(screen.getByText("sidebar-body")).toBeTruthy();
    expect(screen.queryByText("chat-body")).toBeNull();
    expect(screen.queryByText("workspace-body")).toBeNull();
    expect(screen.queryByLabelText("Resize sidebar")).toBeNull();
    expect(screen.queryByLabelText("Resize workspace")).toBeNull();
  });

  it("maximized workspace hides the chat column and fills the remaining width", () => {
    render(<ShellLayout {...baseProps({ workspaceMaximized: true })} />);
    const grid = screen.getByTestId("shell-layout");
    expect(grid.getAttribute("data-maximized")).toBe("true");
    expect(grid.style.gridTemplateColumns).toBe("280px 6px 0px 0px minmax(0, 1fr)");
    expect(screen.queryByText("chat-body")).toBeNull();
    expect(screen.getByText("workspace-body")).toBeTruthy();
    expect(screen.queryByLabelText("Resize workspace")).toBeNull();
  });
});

describe("native slot reporting", () => {
  it("reports a hidden slot when the workspace is not native-hosted", async () => {
    const { ipcClient } = await import("../protocol/ipc");
    const { resetNativeSlotReporterForTests } = await import("../protocol/nativeSlot");
    const { workspaceStore } = await import("../features/workspace/workspaceStore");
    const { WorkspacePane } = await import("../features/workspace/WorkspacePane");
    resetNativeSlotReporterForTests();
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    workspaceStore.applyPatch(9999, {
      isNativeHosted: false,
      isEmpty: true,
      tabs: [],
      activeTabKind: null,
      activeTabId: null,
    });
    render(<WorkspacePane />);
    expect(invokeSpy).toHaveBeenCalledWith("shell.reportNativeSlot", {
      visible: false,
      x: 0,
      y: 0,
      width: 0,
      height: 0,
    });
    invokeSpy.mockRestore();
  });
});

describe("layoutStore", () => {
  it("clamps widths to the same bounds the desktop host enforces", () => {
    expect(clampSidebarWidth(100)).toBe(180);
    expect(clampSidebarWidth(999)).toBe(480);
    expect(clampWorkspaceWidth(100)).toBe(220);
    expect(clampWorkspaceWidth(2000)).toBe(960);
  });

  it("ignores stale patches and applies newer ones", () => {
    layoutStore.resetForTests();
    layoutStore.applyPatch(5, { sidebarWidth: 300 });
    layoutStore.applyPatch(4, { sidebarWidth: 400 });
    expect(layoutStore.getSnapshot().sidebarWidth).toBe(300);
    layoutStore.applyPatch(6, { sidebarWidth: 9999, workspaceVisible: false });
    expect(layoutStore.getSnapshot().sidebarWidth).toBe(480);
    expect(layoutStore.getSnapshot().workspaceVisible).toBe(false);
    layoutStore.resetForTests();
  });
});
