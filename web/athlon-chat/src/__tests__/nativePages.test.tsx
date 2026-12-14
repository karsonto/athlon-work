import { describe, it, expect, beforeEach, vi } from "vitest";
import { render, screen, fireEvent } from "@testing-library/react";
import { layoutStore } from "../state/layoutStore";
import { skillHubStore } from "../state/skillHubStore";
import { SkillHubPage } from "../components/skillhub/SkillHubPage";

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
    });
  });

  it("renders catalog cards and filters by search", () => {
    render(<SkillHubPage />);
    expect(screen.getByTestId("skillhub-page")).toBeTruthy();
    expect(screen.getByText("Demo Skill")).toBeTruthy();
    const input = screen.getByPlaceholderText(/搜索技能/);
    fireEvent.change(input, { target: { value: "zzz-no-match" } });
    expect(screen.queryByText("Demo Skill")).toBeNull();
  });
});
