import { useEffect, useState } from "react";
import { useSyncExternalStore } from "react";
import { CircleAlert, X } from "lucide-react";
import { ipcClient } from "../../protocol/ipc";
import { layoutStore } from "../../state/layoutStore";
import { settingsStore, type SettingsStateSnapshot } from "../../state/settingsStore";
import { t } from "../../utils/i18n";
import { isModelConfigured } from "./modelSetup";

/**
 * First-run notice when the chat model has no endpoint, name, or API key.
 * Configure opens the existing settings dialog on the model section.
 */
export function ModelSetupPrompt() {
  const settings = useSyncExternalStore(
    settingsStore.subscribe,
    settingsStore.getSnapshot,
    settingsStore.getSnapshot
  );
  const layout = useSyncExternalStore(layoutStore.subscribe, layoutStore.getSnapshot, layoutStore.getSnapshot);
  const [ready, setReady] = useState(false);
  const [dismissed, setDismissed] = useState(false);

  useEffect(() => {
    let cancelled = false;
    void ipcClient
      .invoke<Partial<SettingsStateSnapshot>>("settings.getState")
      .then((snap) => {
        if (cancelled || !snap || typeof snap !== "object") return;
        settingsStore.mergeSnapshot(snap);
        setReady(true);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

  if (!ready || dismissed || layout.page === "Settings" || isModelConfigured(settings)) {
    return null;
  }

  const openModelSettings = () => {
    layoutStore.openPage("Settings");
    void ipcClient.invoke("sidebar.navigate", { target: "Settings" }).catch(() => {});
  };

  return (
    <aside className="model-setup-toast" role="status">
      <CircleAlert size={16} className="model-setup-toast-icon" aria-hidden="true" />
      <div className="model-setup-toast-body">
        <div className="model-setup-toast-title">{t("modelSetupTitle", "尚未配置模型")}</div>
        <p className="model-setup-toast-text">
          {t("modelSetupBody", "请填写 API Key、模型名和模型地址，才能开始对话。")}
        </p>
        <div className="model-setup-toast-actions">
          <button type="button" className="model-setup-toast-configure" onClick={openModelSettings}>
            {t("modelSetupConfigure", "去配置")}
          </button>
        </div>
      </div>
      <button
        type="button"
        className="model-setup-toast-close"
        aria-label={t("close", "关闭")}
        onClick={() => setDismissed(true)}
      >
        <X size={14} />
      </button>
    </aside>
  );
}
