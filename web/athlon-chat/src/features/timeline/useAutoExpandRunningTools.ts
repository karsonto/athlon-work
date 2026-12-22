import { useEffect, useState } from "react";
import { ipcClient } from "../../protocol/ipc";

/**
 * Reads Ui.AutoExpandRunningTools once per timeline mount.
 *
 * The settings page and the chat timeline live in separate WebViews, so a change
 * here intentionally does not live-patch an already rendered timeline: it applies
 * on the next session switch or chat reload. The default (false) keeps running
 * commands and file writes folded until the user opens them.
 */
let cached: boolean | null = null;

export function useAutoExpandRunningTools(): boolean {
  const [expandRunning, setExpandRunning] = useState(cached ?? false);

  useEffect(() => {
    if (cached !== null) return;

    let cancelled = false;
    ipcClient
      .invoke<{ autoExpandRunningTools?: boolean }>("settings.getState")
      .then((snap) => {
        const value = Boolean(snap?.autoExpandRunningTools);
        cached = value;
        if (!cancelled) setExpandRunning(value);
      })
      .catch(() => {
        // Bridge unavailable (tests / non-host preview): keep the folded default.
        if (!cancelled) setExpandRunning(false);
      });

    return () => {
      cancelled = true;
    };
  }, []);

  return expandRunning;
}

/** Test helper: drop the per-page cache so each test starts from the host value. */
export function resetAutoExpandRunningToolsCacheForTests(): void {
  cached = null;
}
