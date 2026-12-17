import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import { sidebarStore } from "../features/shell/sidebarStore";
import { DEFAULT_COMPOSER_STATE } from "../features/composer/composerStore";
import { NavigationSidebar } from "../features/shell/NavigationSidebar";
import { ChatHeader } from "../features/shell/ChatHeader";

describe("NavigationSidebar", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    sidebarStore.resetForTests();
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("renders session groups, account bar and dispatches sidebar RPCs", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    sidebarStore.applyPatch(1, {
      enabled: true,
      hasAgentRecords: true,
      groups: [
        {
          key: "ws-1",
          title: "athlon-work",
          workspacePath: "/repo",
          hasWorkspace: true,
          isRemote: false,
          isExpanded: true,
          hasRunningSessions: true,
          runningSessionCount: 1,
          items: [
            {
              id: "sess-1",
              title: "Refactor Chat",
              metaText: "10m",
              statusText: "Running",
              isActive: true,
              isRunning: true,
            },
            {
              id: "sess-2",
              title: "New Chat",
              metaText: "3h",
              statusText: "",
              isActive: false,
              isRunning: false,
            },
          ],
        },
        {
          key: "ws-cloud",
          title: "cloud-demo",
          workspacePath: "cloud://demo",
          hasWorkspace: true,
          isRemote: true,
          isExpanded: false,
          hasRunningSessions: false,
          runningSessionCount: 0,
          items: [
            {
              id: "sess-cloud",
              title: "Remote Chat",
              metaText: "1d",
              statusText: "",
              isActive: false,
              isRunning: false,
            },
          ],
        },
      ],
      account: {
        isSsoUserVisible: true,
        avatarInitial: "K",
        title: "Karson",
        subtitle: "karson@example.com",
      },
    });

    render(<NavigationSidebar />);

    expect(screen.getByText("athlon-work")).toBeInTheDocument();
    expect(screen.getByLabelText("Local workspace")).toBeInTheDocument();
    expect(screen.getByText("cloud-demo")).toBeInTheDocument();
    expect(screen.getByLabelText("Cloud workspace")).toBeInTheDocument();
    expect(screen.getByText("Refactor Chat")).toBeInTheDocument();
    expect(screen.getByText("10m")).toBeInTheDocument();
    expect(screen.getByText("3h")).toBeInTheDocument();
    expect(screen.getByText("Karson")).toBeInTheDocument();
    expect(screen.queryByText("Knowledge")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /New Agent/i }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "sidebar.newSession" })
    );

    fireEvent.click(screen.getByText("Refactor Chat"));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.loadSession",
        params: { sessionId: "sess-1" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: "Stop Refactor Chat" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.stopSession",
        params: { sessionId: "sess-1" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: "Delete New Chat" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.deleteSession",
        params: { sessionId: "sess-2" },
      })
    );
  });

  it("opens bottom ... menu with Capture Window, Settings, Lingshu Teams, and Lingshu Web", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    sidebarStore.applyPatch(1, {
      enabled: true,
      account: {
        isSsoUserVisible: false,
        avatarInitial: "A",
        title: "Lingshu",
        subtitle: "",
      },
    });

    render(<NavigationSidebar />);

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.getByRole("menu")).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Capture Window" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Record Window" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Settings" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Lingshu Teams" })).toBeInTheDocument();
    expect(screen.getByRole("menuitem", { name: "Lingshu Web" })).toBeInTheDocument();
    // Knowledge / Agent Teams live in the composer … menu now.
    expect(screen.queryByRole("menuitem", { name: "Knowledge" })).not.toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: "Agent Teams" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("menuitem", { name: "Settings" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.navigate",
        params: { target: "Settings" },
      })
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Lingshu Teams" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "sidebar.openChatRoom" })
    );

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Lingshu Web" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "sidebar.openAthlonWeb" })
    );
  });
});

describe("ChatHeader", () => {
  beforeEach(() => {
    ipcClient.resetForTests();
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("shows expand-sidebar button when collapsed and triggers theme/context toggles", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    render(
      <ChatHeader
        composer={{
          ...DEFAULT_COMPOSER_STATE,
          enabled: true,
          hasChatMessages: true,
          currentSessionTitle: "Active Thread",
        }}
        layout={{
          mode: "chat",
          page: "Chat",
          sidebarVisible: false,
          sidebarWidth: 280,
          workspaceVisible: true,
          workspaceWidth: 320,
          workspaceMaximized: false,
          isDarkTheme: true,
          themeToggleTooltip: "Toggle theme",
          contextSidebarToggleTooltip: "Toggle workspace panel",
          navigationSidebarToggleTooltip: "Show sidebar",
        }}
      />
    );

    expect(screen.getByText("Active Thread")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /Show sidebar/i }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "shell.toggleNavigationSidebar" })
    );

    fireEvent.click(screen.getByRole("button", { name: /Toggle theme/i }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "shell.toggleTheme" })
    );

    fireEvent.click(screen.getByRole("button", { name: /Toggle workspace panel/i }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({ method: "shell.toggleContextSidebar" })
    );
  });
});
