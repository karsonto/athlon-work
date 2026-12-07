import type { ReactNode } from "react";
import { useEffect, useRef, useState } from "react";
import { Cog, HelpCircle, History, MessageSquarePlus, Trash2 } from "lucide-react";
import type { ConversationHistoryItem, ViewMode } from "../types";

const HOVER_EXPAND_DELAY_MS = 200;

function useWideSidebarBreakpoint() {
  const [wide, setWide] = useState(() =>
    typeof window !== "undefined" ? window.matchMedia("(min-width: 641px)").matches : false,
  );
  useEffect(() => {
    const mq = window.matchMedia("(min-width: 641px)");
    const apply = () => setWide(mq.matches);
    apply();
    mq.addEventListener("change", apply);
    return () => mq.removeEventListener("change", apply);
  }, []);
  return wide;
}

function formatRelativeTime(timestamp: string) {
  const time = new Date(timestamp).getTime();
  if (!Number.isFinite(time)) {
    return "";
  }
  const diffSeconds = Math.round((Date.now() - time) / 1000);
  if (diffSeconds < 60) {
    return "刚刚";
  }
  if (diffSeconds < 3600) {
    return `${Math.floor(diffSeconds / 60)} 分钟前`;
  }
  if (diffSeconds < 86400) {
    return `${Math.floor(diffSeconds / 3600)} 小时前`;
  }
  if (diffSeconds < 86400 * 7) {
    return `${Math.floor(diffSeconds / 86400)} 天前`;
  }
  return new Date(time).toLocaleDateString("zh-CN");
}

interface SidebarProps {
  viewMode: ViewMode;
  history: ConversationHistoryItem[];
  currentHistoryId: string | null;
  onNewConversation: () => void;
  onOpenSettings: () => void;
  onOpenHelp: () => void;
  onClearHistory: () => void;
  onLoadConversation: (id: string) => void;
  onDeleteHistory: (id: string) => void;
}

function MenuButton({
  active,
  collapsed,
  icon,
  label,
  onClick,
}: {
  active?: boolean;
  collapsed: boolean;
  icon: ReactNode;
  label: string;
  onClick: () => void;
}) {
  return (
    <button
      type="button"
      title={label}
      className={[
        "flex h-10 w-full items-center rounded-xl text-left text-sm transition",
        collapsed ? "justify-center px-0" : "gap-3 px-3",
        active ? "bg-brand-soft font-medium text-brand-fg" : "text-fg-muted hover:bg-surface-2 hover:text-fg",
      ].join(" ")}
      onClick={onClick}
    >
      <span className="shrink-0">{icon}</span>
      {!collapsed ? <span className="min-w-0 truncate">{label}</span> : null}
    </button>
  );
}

export function Sidebar({
  viewMode,
  history,
  currentHistoryId,
  onNewConversation,
  onOpenSettings,
  onOpenHelp,
  onClearHistory,
  onLoadConversation,
  onDeleteHistory,
}: SidebarProps) {
  const isDesktop = useWideSidebarBreakpoint();
  const [railHover, setRailHover] = useState(false);
  const hoverTimerRef = useRef<number | null>(null);
  const expanded = !isDesktop || railHover;
  const collapsed = !expanded;

  useEffect(() => {
    return () => {
      if (hoverTimerRef.current) {
        window.clearTimeout(hoverTimerRef.current);
      }
    };
  }, []);

  return (
    <div
      className={["relative shrink-0 self-stretch", isDesktop ? "w-16" : "w-72"].join(" ")}
      onMouseEnter={() => {
        hoverTimerRef.current = window.setTimeout(() => setRailHover(true), HOVER_EXPAND_DELAY_MS);
      }}
      onMouseLeave={() => {
        if (hoverTimerRef.current) {
          window.clearTimeout(hoverTimerRef.current);
          hoverTimerRef.current = null;
        }
        setRailHover(false);
      }}
    >
      <aside
        className={[
          "flex h-full flex-col overflow-hidden border-r border-line bg-surface p-3 transition-[width,box-shadow] duration-200 ease-out",
          isDesktop ? "absolute left-0 top-0 z-30" : "relative",
          expanded ? "w-72 shadow-2xl shadow-black/10" : "w-16 shadow-none",
        ].join(" ")}
      >
        <div className="space-y-1">
          <MenuButton
            collapsed={collapsed}
            active={viewMode !== "vllm" && currentHistoryId === null}
            icon={<MessageSquarePlus size={18} />}
            label="新对话"
            onClick={onNewConversation}
          />
        </div>

        {collapsed ? (
          <div className="mt-4 flex justify-center text-fg-subtle" title="悬停展开，查看历史记录" aria-hidden>
            <History size={18} />
          </div>
        ) : (
          <div className="mt-5 flex min-h-0 flex-1 flex-col">
            <div className="mb-1.5 flex items-center justify-between px-3">
              <span className="text-xs font-medium text-fg-subtle">历史记录</span>
              {history.length > 0 ? (
                <button
                  type="button"
                  className="rounded-md px-1.5 py-0.5 text-xs text-fg-subtle transition hover:bg-surface-2 hover:text-rose-500"
                  onClick={onClearHistory}
                >
                  清空
                </button>
              ) : null}
            </div>
            <div className="-mr-1 min-h-0 flex-1 space-y-0.5 overflow-y-auto pr-1">
              {history.length === 0 ? (
                <div className="px-3 py-4 text-xs leading-5 text-fg-subtle">
                  暂无历史记录，开始对话后会自动保存在本机。
                </div>
              ) : (
                history.map((item) => {
                  const active = item.id === currentHistoryId;
                  return (
                    <div
                      key={item.id}
                      className={[
                        "group relative flex items-center rounded-xl transition",
                        active ? "bg-surface-2" : "hover:bg-surface-2/70",
                      ].join(" ")}
                    >
                      <button
                        type="button"
                        className="min-w-0 flex-1 px-3 py-2 text-left"
                        onClick={() => onLoadConversation(item.id)}
                        title={item.title}
                      >
                        <div
                          className={[
                            "truncate text-sm",
                            active ? "font-medium text-fg" : "text-fg/85",
                          ].join(" ")}
                        >
                          {item.title}
                        </div>
                        <div className="mt-0.5 text-[11px] text-fg-subtle">{formatRelativeTime(item.timestamp)}</div>
                      </button>
                      <button
                        type="button"
                        className="mr-1.5 shrink-0 rounded-lg p-1.5 text-fg-subtle opacity-0 transition hover:bg-surface hover:text-rose-500 focus:opacity-100 group-hover:opacity-100"
                        onClick={() => onDeleteHistory(item.id)}
                        aria-label={`删除「${item.title}」`}
                        title="删除"
                      >
                        <Trash2 size={14} />
                      </button>
                    </div>
                  );
                })
              )}
            </div>
          </div>
        )}

        <div className="mt-auto space-y-1 border-t border-line pt-3">
          <MenuButton collapsed={collapsed} icon={<Cog size={18} />} label="设置" onClick={onOpenSettings} />
          <MenuButton collapsed={collapsed} icon={<HelpCircle size={18} />} label="帮助" onClick={onOpenHelp} />
        </div>
      </aside>
    </div>
  );
}
