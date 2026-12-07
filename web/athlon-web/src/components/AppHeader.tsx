import { Maximize, Minimize, Moon, Sun } from "lucide-react";
import { AthlonIcon } from "./AthlonIcon";

interface AppHeaderProps {
  isFullscreen: boolean;
  isDarkMode: boolean;
  onToggleTheme: () => void;
  onToggleFullscreen: () => void;
}

const ICON_BUTTON_CLASS =
  "inline-flex h-9 w-9 items-center justify-center rounded-xl text-fg-muted transition hover:bg-surface-2 hover:text-fg";

export function AppHeader({ isFullscreen, isDarkMode, onToggleTheme, onToggleFullscreen }: AppHeaderProps) {
  const themeLabel = isDarkMode ? "切换到浅色模式" : "切换到深色模式";
  const fullscreenLabel = isFullscreen ? "退出全屏" : "全屏";

  return (
    <header className="flex h-14 shrink-0 items-center justify-between border-b border-line bg-surface px-4">
      <div className="flex items-center gap-2.5">
        <AthlonIcon className="h-8 w-8 rounded-xl" />
        <div className="flex items-baseline gap-2">
          <h1 className="text-[15px] font-semibold tracking-tight text-fg">CodeAthlon</h1>
          <span className="hidden text-xs text-fg-subtle sm:inline">AI 编程助手</span>
        </div>
      </div>

      <div className="flex items-center gap-1">
        <button type="button" className={ICON_BUTTON_CLASS} onClick={onToggleTheme} aria-label={themeLabel} title={themeLabel}>
          {isDarkMode ? <Sun size={17} /> : <Moon size={17} />}
        </button>
        <button
          type="button"
          className={ICON_BUTTON_CLASS}
          onClick={onToggleFullscreen}
          aria-label={fullscreenLabel}
          title={fullscreenLabel}
        >
          {isFullscreen ? <Minimize size={17} /> : <Maximize size={17} />}
        </button>
      </div>
    </header>
  );
}
