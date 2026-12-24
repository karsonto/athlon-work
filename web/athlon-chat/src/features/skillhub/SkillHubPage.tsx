import { useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import { ipcClient } from "../../protocol/ipc";
import {
  skillHubStore,
  type InstalledSkillItem,
  type SkillHubItem,
  type SkillHubStateSnapshot,
} from "./skillHubStore";
import { t } from "../../utils/i18n";
import { OVERLAY_DISMISS_EVENT } from "../shell/overlayDismiss";
import {
  SKILLHUB_FALLBACK_CARD_HEIGHT,
  computeSkillHubPageSize,
} from "./skillHubPageSize";

type HubView = "catalog" | "installed";

export function SkillHubPage() {
  const state = useSyncExternalStore(
    skillHubStore.subscribe,
    skillHubStore.getSnapshot,
    skillHubStore.getSnapshot
  );
  const [view, setView] = useState<HubView>("catalog");
  const [query, setQuery] = useState("");
  const [installedQuery, setInstalledQuery] = useState("");
  const [category, setCategory] = useState("");
  const [position, setPosition] = useState("");
  const [sort, setSort] = useState<"" | "name" | "category">("");
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(12);
  const [detailId, setDetailId] = useState<string | null>(null);
  const gridHostRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<SkillHubStateSnapshot>>("skillhub.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") skillHubStore.applyPatch(1, snap);
      })
      .catch(() => {});
    void ipcClient.invoke("skillhub.refresh").catch(() => {});
  }, []);

  useEffect(() => {
    setPage(1);
  }, [query, category, position, sort]);

  const categories = useMemo(
    () => uniqueValues(state.items, "category"),
    [state.items]
  );
  const positions = useMemo(
    () => uniqueValues(state.items, "position"),
    [state.items]
  );

  const filtered = useMemo(() => {
    let items = state.items.filter((item) => {
      if (category && trim(item.category) !== category) return false;
      if (position && trim(item.position) !== position) return false;
      const q = query.trim().toLowerCase();
      if (!q) return true;
      const hay = [item.name, item.englishName, item.description, item.category, item.position]
        .join(" ")
        .toLowerCase();
      return hay.includes(q);
    });
    if (sort === "name") {
      items = [...items].sort((a, b) => displayName(a).localeCompare(displayName(b), "zh"));
    } else if (sort === "category") {
      items = [...items].sort((a, b) => {
        const byCat = trim(a.category).localeCompare(trim(b.category), "zh");
        return byCat || displayName(a).localeCompare(displayName(b), "zh");
      });
    }
    return items;
  }, [state.items, query, category, position, sort]);

  const installedFiltered = useMemo(() => {
    const q = installedQuery.trim().toLowerCase();
    const items = state.installedItems ?? [];
    if (!q) return items;
    return items.filter((item) => {
      const hay = [item.name, item.description, item.directoryPath].join(" ").toLowerCase();
      return hay.includes(q);
    });
  }, [state.installedItems, installedQuery]);

  const totalPages = Math.max(1, Math.ceil(filtered.length / pageSize));
  const pageItems = filtered.slice((page - 1) * pageSize, page * pageSize);
  const detail = detailId ? state.items.find((i) => String(i.id) === detailId) ?? null : null;

  useLayoutEffect(() => {
    if (view !== "catalog") return;
    const host = gridHostRef.current;
    if (!host) return;

    const measure = () => {
      const card = host.querySelector<HTMLElement>(".skillhub-card");
      const cardHeight = card?.getBoundingClientRect().height || SKILLHUB_FALLBACK_CARD_HEIGHT;
      const style = getComputedStyle(host);
      const width =
        host.clientWidth - parseFloat(style.paddingLeft || "0") - parseFloat(style.paddingRight || "0");
      const height =
        host.clientHeight - parseFloat(style.paddingTop || "0") - parseFloat(style.paddingBottom || "0");
      const next = computeSkillHubPageSize({
        width,
        height,
        cardHeight,
      });
      setPageSize((prev) => (prev === next ? prev : next));
    };

    measure();
    if (typeof ResizeObserver === "undefined") {
      window.addEventListener("resize", measure);
      return () => window.removeEventListener("resize", measure);
    }

    const observer = new ResizeObserver(measure);
    observer.observe(host);
    return () => observer.disconnect();
  }, [view, pageItems.length, filtered.length]);

  useEffect(() => {
    setPage((current) => Math.min(current, totalPages));
  }, [totalPages]);

  useEffect(() => {
    if (!detailId) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") setDetailId(null);
    };
    const onDismiss = () => setDetailId(null);
    document.addEventListener("keydown", onKeyDown);
    window.addEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      window.removeEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    };
  }, [detailId]);

  const install = async (item: SkillHubItem, mode: "use" | "update") => {
    skillHubStore.setInstalling(String(item.id), mode);
    try {
      await ipcClient.invoke(
        "skillhub.install",
        { id: String(item.id), mode },
        120_000
      );
    } catch {
      /* host shows toast */
    } finally {
      skillHubStore.setInstalling(String(item.id), null);
    }
  };

  const openInstalled = () => {
    setView("installed");
    void ipcClient
      .invoke<{ installedItems?: InstalledSkillItem[] }>("skillhub.openInstalled")
      .then((result) => {
        if (result && Array.isArray(result.installedItems)) {
          skillHubStore.setInstalledItems(result.installedItems);
        }
      })
      .catch(() => {});
  };

  const refreshInstalled = () => {
    void ipcClient
      .invoke<{ installedItems?: InstalledSkillItem[] }>("skillhub.openInstalled")
      .then((result) => {
        if (result && Array.isArray(result.installedItems)) {
          skillHubStore.setInstalledItems(result.installedItems);
        }
      })
      .catch(() => {});
  };

  const uninstall = async (item: InstalledSkillItem) => {
    const name = trim(item.name);
    if (!name) return;
    const ok = window.confirm(
      t("confirmUninstallSkill", "确定删除已安装技能「{0}」？此操作不可恢复。").replace(
        "{0}",
        name
      )
    );
    if (!ok) return;

    skillHubStore.setUninstalling(name, true);
    try {
      await ipcClient.invoke("skillhub.uninstall", { name }, 60_000);
    } catch {
      /* host shows toast */
    } finally {
      skillHubStore.setUninstalling(name, false);
    }
  };

  return (
    <div className="native-page skillhub-page" data-testid="skillhub-page">
      <header className="native-page-header">
        <div className="native-page-header-lead">
          <button
            type="button"
            className="native-page-back"
            onClick={() => {
              if (view === "installed") {
                setView("catalog");
                return;
              }
              void ipcClient.invoke("shell.navigateChat");
            }}
          >
            ← {view === "installed" ? t("backToCatalog", "返回目录") : t("back", "返回")}
          </button>
          <h1 className="native-page-title">
            {view === "installed"
              ? t("installedSkills", "已安装技能")
              : t("skillHub", "Skill Hub")}
          </h1>
          <span className="skillhub-count">
            {view === "installed"
              ? `${installedFiltered.length}/${(state.installedItems ?? []).length}`
              : `${filtered.length}/${state.items.length}`}
          </span>
        </div>
        {view === "catalog" ? (
          <button type="button" className="native-btn" onClick={openInstalled}>
            {t("manageSkills", "管理已安装")}
          </button>
        ) : (
          <button
            type="button"
            className="native-btn"
            disabled={state.isLoading}
            onClick={refreshInstalled}
          >
            {t("refresh", "刷新")}
          </button>
        )}
      </header>

      {view === "installed" ? (
        <InstalledSkillsView
          items={installedFiltered}
          query={installedQuery}
          onQueryChange={setInstalledQuery}
          uninstallingNames={state.uninstallingNames}
          onUninstall={uninstall}
        />
      ) : (
        <div className="skillhub-catalog">
          <div className="skillhub-toolbar">
            <label className="skillhub-search">
              <span className="sr-only">{t("search", "搜索")}</span>
              <input
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder={t("searchSkills", "搜索技能…")}
              />
            </label>
            <select value={position} onChange={(e) => setPosition(e.target.value)}>
              <option value="">{t("allPositions", "全部岗位")}</option>
              {positions.map((p) => (
                <option key={p} value={p}>
                  {p}
                </option>
              ))}
            </select>
            <select
              value={sort}
              onChange={(e) => setSort(e.target.value as "" | "name" | "category")}
            >
              <option value="">{t("sortDefault", "默认排序")}</option>
              <option value="name">{t("sortName", "按名称")}</option>
              <option value="category">{t("sortCategory", "按分类")}</option>
            </select>
            <button
              type="button"
              className="native-btn"
              disabled={state.isLoading}
              onClick={() => void ipcClient.invoke("skillhub.refresh")}
            >
              {state.isLoading ? t("loading", "加载中…") : t("refresh", "刷新")}
            </button>
          </div>

          <div className="skillhub-tabs" role="tablist">
            <button
              type="button"
              className={!category ? "is-active" : undefined}
              onClick={() => setCategory("")}
            >
              {t("all", "全部")}
            </button>
            {categories.map((c) => (
              <button
                key={c}
                type="button"
                className={category === c ? "is-active" : undefined}
                onClick={() => setCategory(c)}
              >
                {c}
              </button>
            ))}
          </div>

          {state.error ? (
            <div className="native-page-empty skillhub-error">{state.error}</div>
          ) : pageItems.length === 0 ? (
            <div className="native-page-empty" ref={gridHostRef}>
              {state.emptyMessage || t("noSkills", "暂无技能")}
            </div>
          ) : (
            <div className="skillhub-grid-host" ref={gridHostRef}>
            <div className="skillhub-grid">
              {pageItems.map((item) => {
                const action = actionOf(item);
                const pending = state.installingIds[String(item.id)];
                return (
                  <article
                    key={String(item.id)}
                    className="skillhub-card"
                    onClick={() => setDetailId(String(item.id))}
                  >
                    <div className="skillhub-card-icon">{initial(item)}</div>
                    <div className="skillhub-card-body">
                      <h3>{displayName(item)}</h3>
                      <p className="skillhub-card-meta">
                        {[trim(item.category), trim(item.position)].filter(Boolean).join(" · ")}
                      </p>
                      <p className="skillhub-card-desc">{trim(item.description)}</p>
                    </div>
                    <div
                      className="skillhub-card-actions"
                      onClick={(e) => e.stopPropagation()}
                    >
                      {pending ? (
                        <button type="button" className="native-btn native-btn-primary" disabled>
                          {pending === "update"
                            ? t("updating", "更新中…")
                            : t("installing", "安装中…")}
                        </button>
                      ) : action === "installed" ? (
                        <span className="skillhub-installed">{t("installed", "已安装")}</span>
                      ) : (
                        <button
                          type="button"
                          className={
                            action === "update"
                              ? "native-btn"
                              : "native-btn native-btn-primary"
                          }
                          onClick={() => void install(item, action === "update" ? "update" : "use")}
                        >
                          {action === "update" ? t("update", "更新") : t("install", "安装")}
                        </button>
                      )}
                    </div>
                  </article>
                );
              })}
            </div>
            </div>
          )}

          {totalPages > 1 ? (
            <div className="skillhub-pager">
              <button type="button" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>
                {t("prev", "上一页")}
              </button>
              <span>
                {page}/{totalPages}
              </span>
              <button
                type="button"
                disabled={page >= totalPages}
                onClick={() => setPage((p) => p + 1)}
              >
                {t("next", "下一页")}
              </button>
            </div>
          ) : null}

          {detail ? (
            <div className="skillhub-drawer-backdrop" onClick={() => setDetailId(null)}>
              <aside
                className="skillhub-drawer"
                onClick={(e) => e.stopPropagation()}
                role="dialog"
                aria-label={displayName(detail)}
              >
                <header>
                  <h2>{displayName(detail)}</h2>
                  <button type="button" onClick={() => setDetailId(null)}>
                    ×
                  </button>
                </header>
                <p className="skillhub-card-meta">
                  {[trim(detail.category), trim(detail.position), trim(detail.englishName)]
                    .filter(Boolean)
                    .join(" · ")}
                </p>
                <p>{trim(detail.description)}</p>
                {formatSize(detail.packageSize) ? (
                  <p className="skillhub-card-meta">{formatSize(detail.packageSize)}</p>
                ) : null}
              </aside>
            </div>
          ) : null}
        </div>
      )}
    </div>
  );
}

function InstalledSkillsView({
  items,
  query,
  onQueryChange,
  uninstallingNames,
  onUninstall,
}: {
  items: InstalledSkillItem[];
  query: string;
  onQueryChange: (value: string) => void;
  uninstallingNames: Record<string, true>;
  onUninstall: (item: InstalledSkillItem) => void;
}) {
  return (
    <div className="skillhub-installed-view" data-testid="skillhub-installed">
      <div className="skillhub-toolbar">
        <label className="skillhub-search">
          <span className="sr-only">{t("search", "搜索")}</span>
          <input
            value={query}
            onChange={(e) => onQueryChange(e.target.value)}
            placeholder={t("searchInstalledSkills", "搜索已安装技能…")}
          />
        </label>
      </div>

      {items.length === 0 ? (
        <div className="native-page-empty">{t("noInstalledSkills", "暂无已安装技能")}</div>
      ) : (
        <div className="skillhub-table-wrap">
          <table className="skillhub-table">
            <thead>
              <tr>
                <th scope="col">{t("skillName", "名称")}</th>
                <th scope="col">{t("description", "描述")}</th>
                <th scope="col">{t("status", "状态")}</th>
                <th scope="col">{t("path", "路径")}</th>
                <th scope="col">{t("actions", "操作")}</th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => {
                const name = trim(item.name);
                const pending = Boolean(uninstallingNames[name]);
                return (
                  <tr key={name || item.directoryPath}>
                    <td className="skillhub-table-name">{name}</td>
                    <td className="skillhub-table-desc">{trim(item.description) || "—"}</td>
                    <td>
                      {item.enabled === false
                        ? t("disabled", "已禁用")
                        : t("enabled", "已启用")}
                    </td>
                    <td className="skillhub-table-path" title={trim(item.directoryPath)}>
                      {trim(item.directoryPath) || "—"}
                    </td>
                    <td>
                      <button
                        type="button"
                        className="native-btn skillhub-uninstall-btn"
                        disabled={pending || !name}
                        onClick={() => onUninstall(item)}
                      >
                        {pending ? t("deleting", "删除中…") : t("delete", "删除")}
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

function trim(v: unknown): string {
  return String(v ?? "").trim();
}

function displayName(item: SkillHubItem): string {
  return trim(item.name || item.englishName) || String(item.id);
}

function initial(item: SkillHubItem): string {
  const name = displayName(item);
  return name ? name.charAt(0).toUpperCase() : "?";
}

function actionOf(item: SkillHubItem): "use" | "update" | "installed" {
  const a = String(item.availability || "").toLowerCase();
  if (a === "update" || a === "installed" || a === "use") return a;
  return item.installed ? "installed" : "use";
}

function uniqueValues(items: SkillHubItem[], field: "category" | "position"): string[] {
  const seen: string[] = [];
  for (const item of items) {
    const v = trim(item[field]);
    if (v && !seen.includes(v)) seen.push(v);
  }
  return seen.sort((a, b) => a.localeCompare(b, "zh"));
}

function formatSize(bytes?: number): string {
  const n = Number(bytes);
  if (!n || n < 0) return "";
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(n < 10 * 1024 ? 1 : 0)} KB`;
  return `${(n / (1024 * 1024)).toFixed(1)} MB`;
}
