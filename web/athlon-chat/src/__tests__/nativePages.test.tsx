import { describe, it, expect, beforeEach, vi } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { layoutStore } from "../features/shell/layoutStore";
import { skillHubStore } from "../features/skillhub/skillHubStore";
import { SkillHubPage } from "../features/skillhub/SkillHubPage";

vi.mock("../protocol/ipc", () => ({
  ipcClient: {
    invoke: vi.fn().mockResolvedValue({}),
    invokeWithFiles: vi.fn().mockResolvedValue({}),
  },
}));

describe("layoutStore page routing", () => {
  beforeEach(() => layoutStore.resetForTests());

  it("accepts shell page keys from host patches", () => {
    layoutStore.applyPatch(1, { mode: "chat", page: "SkillHub" });
    expect(layoutStore.getSnapshot().page).toBe("SkillHub");
    layoutStore.applyPatch(2, { page: "Settings" as const });
    expect(layoutStore.getSnapshot().page).toBe("Settings");
  });
});

describe("SkillHubPage", () => {
  beforeEach(() => {
    skillHubStore.resetForTests();
    skillHubStore.applyPatch(1, {
      isLoading: false,
      items: [
        {
          id: "1",
          name: "Demo Skill",
          category: "工具",
          availability: "use",
        },
      ],
      installedItems: [
        {
          name: "local-skill",
          description: "Local only",
          directoryPath: "/tmp/skills/local-skill",
          enabled: true,
        },
      ],
    });
  });

  it("renders catalog cards and filters by search", async () => {
    render(<SkillHubPage />);
    expect(screen.getByTestId("skillhub-page")).toBeTruthy();
    await waitFor(() => expect(screen.getByText("Demo Skill")).toBeTruthy());
    const input = screen.getByPlaceholderText(/搜索技能/);
    fireEvent.change(input, { target: { value: "zzz-no-match" } });
    expect(screen.queryByText("Demo Skill")).toBeNull();
  });

  it("opens installed skills table without leaving Skill Hub", async () => {
    const { ipcClient } = await import("../protocol/ipc");
    render(<SkillHubPage />);
    await waitFor(() => expect(screen.getByRole("button", { name: /管理已安装/ })).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: /管理已安装/ }));
    expect(screen.getByTestId("skillhub-installed")).toBeTruthy();
    expect(screen.getByText("local-skill")).toBeTruthy();
    expect(screen.getByRole("button", { name: /删除/ })).toBeTruthy();
    expect(ipcClient.invoke).toHaveBeenCalledWith("skillhub.openInstalled");
    expect(ipcClient.invoke).not.toHaveBeenCalledWith("shell.navigateChat");
  });
});
