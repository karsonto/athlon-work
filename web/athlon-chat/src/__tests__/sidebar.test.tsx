import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { ipcClient } from "../protocol/ipc";
import { sidebarStore } from "../state/sidebarStore";
import { DEFAULT_COMPOSER_STATE } from "../state/composerStore";
import { NavigationSidebar } from "../components/sidebar/NavigationSidebar";
import { ChatHeader } from "../components/ChatHeader";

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

  it("renders session groups, tools nav, account bar and dispatches sidebar RPCs", () => {
    const postMock = window.chrome!.webview!.postMessage as ReturnType<typeof vi.fn>;
    sidebarStore.applyPatch(1, {
      enabled: true,
      hasAgentRecords: true,
      isToolsNavExpanded: true,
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
              metaText: "10m ago",
              statusText: "Running",
              isActive: true,
              isRunning: true,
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
    expect(screen.getByText("Refactor Chat")).toBeInTheDocument();
    expect(screen.getByText("Knowledge")).toBeInTheDocument();
    expect(screen.getByText("Karson")).toBeInTheDocument();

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

    fireEvent.click(screen.getByRole("button", { name: "Settings" }));
    expect(postMock).toHaveBeenCalledWith(
      expect.objectContaining({
        method: "sidebar.navigate",
        params: { target: "Settings" },
      })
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
        state={{
          ...DEFAULT_COMPOSER_STATE,
          enabled: true,
          hasChatMessages: true,
          currentSessionTitle: "Active Thread",
          isNavigationSidebarVisible: false,
          isContextSidebarVisible: true,
          isDarkTheme: true,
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
