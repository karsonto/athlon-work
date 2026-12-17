import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent } from "@testing-library/react";
import { WorkspacePane } from "../features/workspace/WorkspacePane";
import { StatusFooter } from "../features/timeline/StatusFooter";
import { workspaceStore } from "../features/workspace/workspaceStore";
import { DEFAULT_COMPOSER_STATE } from "../features/composer/composerStore";
import { ipcClient } from "../protocol/ipc";

describe("WorkspacePane", () => {
  let version = 1;

  beforeEach(() => {
    vi.restoreAllMocks();
    version += 10;
    workspaceStore.resetForTests();
    workspaceStore.applyPatch(version, {
      enabled: true,
      contentOnly: false,
      isEmpty: true,
      isMaximized: false,
      canMaximize: false,
      isNativeHosted: false,
      hasSessionWorkspace: true,
      activeTabId: null,
      activeTabKind: null,
      tabs: [],
      files: [],
      skills: [],
      mcpServers: [],
      changes: null,
    });
  });

  it("renders launcher cards when no tab is open and opens a tab via IPC", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    render(<WorkspacePane contentOnly={false} />);

    const filesCard = screen.getByRole("button", { name: "Files" });
    fireEvent.click(filesCard);
    expect(invokeSpy).toHaveBeenCalledWith("workspace.openTab", { kind: "files" });
  });

  it("hides chrome when contentOnly so WPF tabs are not duplicated", () => {
    version += 1;
    workspaceStore.applyPatch(version, {
      contentOnly: true,
      isEmpty: false,
      isNativeHosted: false,
      activeTabId: "tab-changes",
      activeTabKind: "changes",
      tabs: [{ id: "tab-changes", kind: "changes", title: "改动", canClose: true }],
      changes: { headline: "", addedText: "", removedText: "", files: [] },
    });

    const { container } = render(<WorkspacePane contentOnly />);
    expect(container.querySelector(".ws-tabbar")).toBeNull();
    expect(container.querySelector(".ws-pane-content-only")).toBeTruthy();
  });

  it("renders typed file icons in the files panel", () => {
    vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    version += 1;
    workspaceStore.applyPatch(version, {
      contentOnly: true,
      isEmpty: false,
      hasSessionWorkspace: true,
      activeTabId: "tab-files",
      activeTabKind: "files",
      tabs: [{ id: "tab-files", kind: "files", title: "Files", canClose: true }],
      files: [
        {
          name: "Program.cs",
          path: "Program.cs",
          isDirectory: false,
          isPlaceholder: false,
          isExpanded: false,
          iconKind: "csharp",
          children: [],
        },
      ],
    });

    const { container } = render(<WorkspacePane contentOnly />);
    expect(container.querySelector('.ws-file-icon[title="csharp"]')).toBeTruthy();
    expect(screen.getByText("Program.cs")).toBeTruthy();
  });

  it("renders skills panel and toggles skill via IPC", () => {
    const invokeSpy = vi.spyOn(ipcClient, "invoke").mockResolvedValue({});
    version += 1;
    workspaceStore.applyPatch(version, {
      contentOnly: false,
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

    const { container } = render(<WorkspacePane />);
    const toggleBtn = container.querySelector(".composer-pill-btn") as HTMLButtonElement;
    expect(toggleBtn).toBeTruthy();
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
