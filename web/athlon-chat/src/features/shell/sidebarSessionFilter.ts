import { type SidebarRecordGroup, type SidebarSessionItem } from "./sidebarStore";

export function filterSidebarGroups(
  groups: SidebarRecordGroup[],
  query: string
): SidebarRecordGroup[] {
  const q = query.trim().toLowerCase();
  const pinned: SidebarSessionItem[] = [];
  const seen = new Set<string>();

  const filtered = groups
    .map((group) => {
      const items = group.items.filter((item) => {
        if (item.isPinned && !seen.has(item.id)) {
          seen.add(item.id);
          pinned.push(item);
        }
        if (item.isPinned) return false;
        if (!q) return true;
        return item.title.toLowerCase().includes(q);
      });
      return { ...group, items, isExpanded: q ? items.length > 0 || group.isExpanded : group.isExpanded };
    })
    .filter((group) => !q || group.items.length > 0);

  const pinnedFiltered = q
    ? pinned.filter((item) => item.title.toLowerCase().includes(q))
    : pinned;

  if (pinnedFiltered.length === 0) {
    return filtered;
  }

  return [
    {
      key: "__pinned__",
      title: "Pinned",
      workspacePath: "",
      hasWorkspace: false,
      isRemote: false,
      isExpanded: true,
      hasRunningSessions: pinnedFiltered.some((item) => item.isRunning),
      runningSessionCount: pinnedFiltered.filter((item) => item.isRunning).length,
      items: pinnedFiltered,
    },
    ...filtered,
  ];
}
