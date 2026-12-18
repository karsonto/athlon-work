import { useEffect } from "react";
import { useSyncExternalStore } from "react";
import { ipcClient } from "../../protocol/ipc";
import { applyUiFontSize, UI_FONT_SIZE_DEFAULT } from "./uiFontSize";
import { settingsStore, type SettingsStateSnapshot } from "./settingsStore";

/** Keep `:root --app-font-size` in sync with host settings (and seed on mount). */
export function useUiFontSize(): void {
  const state = useSyncExternalStore(
    settingsStore.subscribe,
    settingsStore.getSnapshot,
    settingsStore.getSnapshot
  );

  useEffect(() => {
    void ipcClient
      .invoke<Partial<SettingsStateSnapshot>>("settings.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") {
          settingsStore.mergeSnapshot(snap);
        }
      })
      .catch(() => {
        applyUiFontSize(UI_FONT_SIZE_DEFAULT);
      });
  }, []);

  useEffect(() => {
    applyUiFontSize(state.fontSize ?? UI_FONT_SIZE_DEFAULT);
  }, [state.fontSize]);
}
