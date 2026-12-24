import { useEffect, useSyncExternalStore } from "react";
import { useDraggableDialog } from "./useDraggableDialog";
import { ipcClient } from "../../protocol/ipc";
import { sidebarStore } from "./sidebarStore";
import { t } from "../../utils/i18n";
import { OVERLAY_DISMISS_EVENT } from "./overlayDismiss";

function call(method: string, params?: Record<string, unknown>) {
  void ipcClient.invoke(method, params).catch(() => {});
}

/**
 * Software Update system dialog — version transition + download status + actions.
 * No What's New / release-notes section.
 */
export function SoftwareUpdateModal() {
  const sidebar = useSyncExternalStore(sidebarStore.subscribe, sidebarStore.getSnapshot, sidebarStore.getSnapshot);
  const update = sidebar.update;
  const open = Boolean(update?.dialogVisible && update?.visible !== false && (update?.targetVersion || update?.dialogVisible));
  const { dialogStyle, dragHandleProps } = useDraggableDialog(open);
  const busy = Boolean(update?.isInstalling) || update?.status === "applying";

  useEffect(() => {
    if (!update?.dialogVisible) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape" && !busy) call("sidebar.updateLater");
    };
    const onDismiss = () => {
      if (!busy) call("sidebar.updateLater");
    };
    document.addEventListener("keydown", onKeyDown);
    window.addEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      window.removeEventListener(OVERLAY_DISMISS_EVENT, onDismiss);
    };
  }, [update?.dialogVisible, busy]);

  if (!update?.dialogVisible) {
    return null;
  }

  const progress = Math.max(0, Math.min(100, Number(update.progress) || 0));
  const showBar = update.status === "downloading" || update.status === "ready" || update.status === "applying" || progress > 0;

  const dismissLater = () => {
    if (!busy) call("sidebar.updateLater");
  };

  return (
    <div
      className="update-modal"
      role="dialog"
      aria-modal="true"
      aria-labelledby="update-modal-title"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) dismissLater();
      }}
    >
      <div className="update-dialog" style={dialogStyle}>
        <header className="update-dialog-header dialog-drag-handle" {...dragHandleProps}>
          <h2 id="update-modal-title" className="update-dialog-title">
            {update.title || t("updateDialogTitle", "软件更新")}
          </h2>
          <p className="update-dialog-subtitle">
            {update.subtitle || t("updateDialogSubtitle", "有新版本可用")}
          </p>
        </header>

        <div className="update-dialog-body">
          {(update.currentVersion || update.targetVersion) && (
            <div className="update-version-row" aria-label="version">
              <span className="update-version">{update.currentVersion || "—"}</span>
              <span className="update-version-arrow" aria-hidden="true">
                →
              </span>
              <span className="update-version is-target">{update.targetVersion || "—"}</span>
            </div>
          )}

          <div className="update-status-block">
            <p className="update-status-text">
              {update.statusMessage ||
                (update.status === "ready"
                  ? t("updateDownloadComplete", "下载完成，可以安装。")
                  : t("updateDownloading", "正在下载更新…"))}
            </p>
            {showBar ? (
              <div
                className="update-progress"
                role="progressbar"
                aria-valuemin={0}
                aria-valuemax={100}
                aria-valuenow={progress}
              >
                <div className="update-progress-fill" style={{ width: `${progress}%` }} />
              </div>
            ) : null}
          </div>
        </div>

        <footer className="update-dialog-footer">
          <button
            type="button"
            className="update-btn update-btn-ghost"
            disabled={busy}
            onClick={() => call("sidebar.updateSkip")}
          >
            {update.skipLabel || t("updateSkip", "跳过此版本")}
          </button>
          <div className="update-dialog-footer-right">
            <button
              type="button"
              className="update-btn update-btn-secondary"
              disabled={busy}
              onClick={() => call("sidebar.updateLater")}
            >
              {update.laterLabel || t("updateLater", "稍后")}
            </button>
            <button
              type="button"
              className="update-btn update-btn-primary"
              disabled={busy && update.status === "applying"}
              onClick={() => call("sidebar.updateRestart")}
            >
              {update.restartLabel || t("updateRestart", "立即重启")}
            </button>
          </div>
        </footer>
      </div>
    </div>
  );
}
