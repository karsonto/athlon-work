import { AlertCircle } from "lucide-react";
import { useSyncExternalStore } from "react";
import { composerStore } from "../state/composerStore";
import { ipcClient } from "../protocol/ipc";

export function ErrorBanner() {
  const state = useSyncExternalStore(
    composerStore.subscribe,
    composerStore.getSnapshot,
    composerStore.getSnapshot
  );
  const banner = state.errorBanner;
  if (!banner?.visible || !banner.message) return null;

  return (
    <div className="shell-error-banner" role="alert">
      <div className="shell-error-banner-icon" aria-hidden="true">
        <AlertCircle size={12} />
      </div>
      <div className="shell-error-banner-message" title={banner.message}>
        {banner.message}
      </div>
      <div className="shell-error-banner-actions">
        <button
          type="button"
          className="shell-error-banner-btn"
          disabled={banner.isResuming}
          onClick={() => void ipcClient.invoke("shell.errorDismiss").catch(() => {})}
        >
          {banner.dismissLabel || "Dismiss"}
        </button>
        {banner.canResume ? (
          <button
            type="button"
            className="shell-error-banner-btn primary"
            disabled={banner.isResuming}
            onClick={() => void ipcClient.invoke("shell.errorResume").catch(() => {})}
          >
            {banner.isResuming
              ? banner.resumingLabel || "Resuming…"
              : banner.resumeLabel || "Resume"}
          </button>
        ) : null}
      </div>
    </div>
  );
}
