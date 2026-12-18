import { useEffect, useState } from "react";
import { ShieldCheck, Trash2 } from "lucide-react";
import { ipcClient } from "../../protocol/ipc";
import { SettingsMethods } from "../../protocol/methods";
import { t } from "../../utils/i18n";

interface ComputerUseGrant {
  appKey: string;
  displayName: string;
  decision: string;
}

/**
 * Saved computer-use application decisions. Revoking sends the next use of that application back
 * through the approval card, which is the only way to undo an earlier "always allow".
 */
export function ComputerUseGrantsPanel() {
  const [grants, setGrants] = useState<ComputerUseGrant[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let cancelled = false;
    void ipcClient
      .invoke<ComputerUseGrant[]>(SettingsMethods.ComputerUseGrants)
      .then((value) => {
        if (!cancelled) {
          setGrants(Array.isArray(value) ? value : []);
        }
      })
      .catch(() => {
        if (!cancelled) {
          setGrants([]);
        }
      })
      .finally(() => {
        if (!cancelled) {
          setLoading(false);
        }
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const revoke = (appKey: string) => {
    setGrants((prev) => prev.filter((grant) => grant.appKey !== appKey));
    void ipcClient.invoke(SettingsMethods.RevokeComputerUseGrant, { appKey }).catch(() => {});
  };

  if (loading) {
    return null;
  }

  return (
    <div className="cu-grants">
      <div className="cu-grants-title">
        <ShieldCheck size={13} />
        <span>{t("cuGrantsTitle", "已授权应用")}</span>
      </div>
      {grants.length === 0 ? (
        <div className="cu-grants-empty">
          {t("cuGrantsEmpty", "暂无记录；首次操作某个应用时会询问一次。")}
        </div>
      ) : (
        grants.map((grant) => (
          <div key={grant.appKey} className="cu-grants-row">
            <span className={`cu-grants-badge ${grant.decision}`}>{grant.decision}</span>
            <span className="cu-grants-name" title={grant.appKey}>
              {grant.displayName || grant.appKey}
            </span>
            <button
              type="button"
              className="cu-grants-revoke"
              title={t("cuGrantsRevoke", "撤销")}
              aria-label={t("cuGrantsRevoke", "撤销")}
              onClick={() => revoke(grant.appKey)}
            >
              <Trash2 size={12} />
            </button>
          </div>
        ))
      )}
    </div>
  );
}
