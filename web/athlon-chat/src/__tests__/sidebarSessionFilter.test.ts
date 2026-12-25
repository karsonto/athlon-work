import { describe, expect, it } from "vitest";
import { filterSidebarGroups } from "../features/shell/sidebarSessionFilter";
import { type SidebarRecordGroup } from "../features/shell/sidebarStore";

const groups: SidebarRecordGroup[] = [
  {
    key: "ws",
    title: "Work",
    workspacePath: "F:/work",
    hasWorkspace: true,
    isRemote: false,
    isExpanded: true,
    hasRunningSessions: false,
    runningSessionCount: 0,
    items: [
      {
        id: "a",
        title: "Alpha plan",
        metaText: "",
        statusText: "",
        isActive: false,
        isRunning: false,
        isPinned: true,
      },
      {
        id: "b",
        title: "Beta notes",
        metaText: "",
        statusText: "",
        isActive: true,
        isRunning: false,
      },
    ],
  },
];

describe("filterSidebarGroups", () => {
  it("surfaces pinned sessions above workspace groups", () => {
    const next = filterSidebarGroups(groups, "");
    expect(next[0]?.key).toBe("__pinned__");
    expect(next[0]?.items.map((item) => item.id)).toEqual(["a"]);
  });

  it("filters by title", () => {
    const next = filterSidebarGroups(groups, "beta");
    expect(next.some((group) => group.items.some((item) => item.id === "b"))).toBe(true);
    expect(next.some((group) => group.key === "__pinned__")).toBe(false);
  });
});
