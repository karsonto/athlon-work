import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent } from "@testing-library/react";
import { WorkspacePane } from "../components/workspace/WorkspacePane";
import { StatusFooter } from "../components/StatusFooter";
import { workspaceStore } from "../state/workspaceStore";
import { DEFAULT_COMPOSER_STATE } from "../state/composerStore";
import { ipcClient } from "../protocol/ipc";

describe("WorkspacePane", () => {
  let version = 1;

  beforeEach(() => {
    vi.restoreAllMocks();
    version += 10;
    workspaceStore.applyPatch(version, {
      enabled: true,
      isEmpty: true,
      isMaximized: false,
      canMaximize: false,
      isNativeHosted: false,
      activeTabId: null,
      activeTabKind: null,
      tabs: [],
      files: [],
      skills: [],
      changes: null,
    });
  });

  it("renders launcher cards when no tab is open and opens a tab via IPC", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    render(<WorkspacePane />);

    const filesCard = screen.getByRole("button", { name: "Files" });
    fireEvent.click(filesCard);
    expect(invokeSpy).toHaveBeenCalledWith("workspace.openTab", { kind: "files" });
  });

  it("switches to header-only mode when a native Browser or Terminal tab is active", () => {
    vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    version += 1;
    workspaceStore.applyPatch(version, {
      isEmpty: false,
      isNativeHosted: true,
      activeTabId: "tab-browser",
      activeTabKind: "browser",
      tabs: [{ id: "tab-browser", kind: "browser", title: "Browser", canClose: true }],
    });

    const { container } = render(<WorkspacePane />);
    expect(screen.getByText("Browser")).toBeTruthy();
    expect(container.querySelector(".ws-content")).toBeNull();
  });

  it("renders skills panel and toggles skill via IPC", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    version += 1;
    workspaceStore.applyPatch(version, {
      isEmpty: false,
      isNativeHosted: false,
      activeTabId: "tab-skills",
      activeTabKind: "skills",
      tabs: [{ id: "tab-skills", kind: "skills", title: "Skills", canClose: true }],
      skills: [
        {
          name: "git-helper",
          description: "Git automation",
          directoryPath: "/skills/git-helper",
          isEnabled: true,
        },
      ],
    });

    render(<WorkspacePane />);
    const toggleBtn = screen.getByRole("button", { name: "On" });
    fireEvent.click(toggleBtn);
    expect(invokeSpy).toHaveBeenCalledWith("workspace.toggleSkill", {
      name: "git-helper",
    });
  });
});

describe("StatusFooter", () => {
  it("renders model status, model name, usage line, and logs path", () => {
    render(
      <StatusFooter
        state={{
          ...DEFAULT_COMPOSER_STATE,
          enabled: true,
          localModelStatus: "已就绪",
          modelName: "gpt-5.4",
          sessionUsageLine: "1.2K tokens · 2 turns",
          logsPath: "/tmp/athlon.log",
        }}
      />
    );

    expect(screen.getByText("已就绪")).toBeTruthy();
    expect(screen.getByText("gpt-5.4")).toBeTruthy();
    expect(screen.getByText("1.2K tokens · 2 turns")).toBeTruthy();
    expect(screen.getByText("Logs: /tmp/athlon.log")).toBeTruthy();
  });
});
