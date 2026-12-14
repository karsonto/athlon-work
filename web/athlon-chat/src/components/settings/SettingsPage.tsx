import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { ipcClient } from "../../protocol/ipc";
import { settingsStore, type SettingsStateSnapshot } from "../../state/settingsStore";
import { t } from "../../utils/i18n";

type FieldKey = string;

const pendingFields: Record<string, unknown> = {};
const pendingSecrets: Record<string, string> = {};
let flushChain: Promise<void> = Promise.resolve();

function queueField(field: string, value: unknown) {
  pendingFields[field] = value;
}

function queueSecret(which: string, value: string) {
  pendingSecrets[which] = value;
}

function flushPending(): Promise<void> {
  const fields = { ...pendingFields };
  const secrets = { ...pendingSecrets };
  for (const key of Object.keys(pendingFields)) delete pendingFields[key];
  for (const key of Object.keys(pendingSecrets)) delete pendingSecrets[key];

  const work: Promise<unknown>[] = [];
  if (Object.keys(fields).length > 0) {
    work.push(ipcClient.invoke("settings.patch", fields).catch(() => {}));
  }
  for (const [which, value] of Object.entries(secrets)) {
    work.push(ipcClient.invoke("settings.setSecret", { which, value }).catch(() => {}));
  }
  if (work.length === 0) return flushChain;
  flushChain = flushChain.then(() => Promise.all(work).then(() => undefined));
  return flushChain;
}

function patch(fields: Record<string, unknown>) {
  for (const [key, value] of Object.entries(fields)) queueField(key, value);
  void flushPending();
}

async function saveSettings() {
  await flushPending();
  await ipcClient.invoke("settings.save").catch(() => {});
}

function Field({
  label,
  value,
  field,
  hint,
  multiline = false,
}: {
  label: string;
  value: string | number | undefined;
  field: FieldKey;
  hint?: string;
  multiline?: boolean;
}) {
  const text = String(value ?? "");
  const [local, setLocal] = useState(text);
  const localRef = useRef(text);
  const focused = useRef(false);

  useEffect(() => {
    if (!focused.current) {
      localRef.current = text;
      setLocal(text);
    }
  }, [text]);

  const write = (next: string) => {
    localRef.current = next;
    setLocal(next);
    queueField(field, next);
  };

  const commit = () => {
    queueField(field, localRef.current);
    void flushPending();
  };

  return (
    <div className="native-field">
      <label>{label}</label>
      {multiline ? (
        <textarea
          value={local}
          onFocus={() => {
            focused.current = true;
          }}
          onBlur={() => {
            focused.current = false;
            commit();
          }}
          onChange={(e) => write(e.target.value)}
        />
      ) : (
        <input
          value={local}
          onFocus={() => {
            focused.current = true;
          }}
          onBlur={() => {
            focused.current = false;
            commit();
          }}
          onChange={(e) => write(e.target.value)}
        />
      )}
      {hint ? <p className="native-hint">{hint}</p> : null}
    </div>
  );
}

function Check({
  label,
  checked,
  field,
  disabled,
}: {
  label: string;
  checked?: boolean;
  field: FieldKey;
  disabled?: boolean;
}) {
  return (
    <label className="native-check">
      <input
        type="checkbox"
        checked={Boolean(checked)}
        disabled={disabled}
        onChange={(e) => patch({ [field]: e.target.checked })}
      />
      {label}
    </label>
  );
}

function SecretField({
  label,
  which,
  hint,
  secrets,
}: {
  label: string;
  which: "model" | "embedding" | "tts";
  hint?: string;
  secrets: SettingsStateSnapshot["secrets"];
}) {
  const info = secrets?.[which];
  const revealed = Boolean(info?.revealed);
  const showMask = Boolean(info?.showMask);
  const [local, setLocal] = useState("");
  const wasRevealed = useRef(false);

  useEffect(() => {
    if (wasRevealed.current && !revealed) setLocal("");
    wasRevealed.current = revealed;
  }, [revealed]);

  return (
    <div className="native-field">
      <label>
        {label}
        {info?.hasStored ? ` (${t("stored", "已保存")})` : ""}
      </label>
      <div className="native-field-row">
        <input
          type={revealed ? "text" : "password"}
          autoComplete="off"
          placeholder={showMask && !local ? "*****" : ""}
          value={local}
          onChange={(e) => {
            setLocal(e.target.value);
            queueSecret(which, e.target.value);
          }}
          onBlur={() => void flushPending()}
        />
        <button
          type="button"
          className="native-btn"
          title={t("toggleSecret", "显示 / 隐藏 API Key")}
          onClick={() => {
            void (async () => {
              await flushPending();
              const res = await ipcClient
                .invoke<{ revealed?: boolean; value?: string }>("settings.revealSecret", { which })
                .catch(() => null);
              if (!res) return;
              if (res.revealed && typeof res.value === "string") setLocal(res.value);
              if (res.revealed === false) setLocal("");
            })();
          }}
        >
          {revealed ? t("hide", "隐藏") : t("reveal", "显示")}
        </button>
      </div>
      {hint ? <p className="native-hint">{hint}</p> : null}
    </div>
  );
}

export function SettingsPage() {
  const state = useSyncExternalStore(
    settingsStore.subscribe,
    settingsStore.getSnapshot,
    settingsStore.getSnapshot
  );

  useEffect(() => {
    void ipcClient
      .invoke<Partial<SettingsStateSnapshot>>("settings.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") settingsStore.mergeSnapshot(snap);
      })
      .catch(() => {});
  }, []);

  const s = state as Record<string, unknown>;
  const str = (k: string) => String(s[k] ?? "");
  const bool = (k: string) => Boolean(s[k]);

  return (
    <div className="native-page" data-testid="settings-page">
      <header className="native-page-header">
        <div className="native-page-header-lead">
          <button
            type="button"
            className="native-page-back"
            onClick={() => void ipcClient.invoke("settings.navigateChat")}
          >
            ← {t("back", "返回")}
          </button>
          <h1 className="native-page-title">{t("settings", "设置")}</h1>
        </div>
        <button
          type="button"
          className="native-btn native-btn-primary"
          onClick={() => void saveSettings()}
        >
          {t("save", "保存")}
        </button>
      </header>

      <div className="native-form">
        <section className="native-card">
          <h2>{t("settingsModel", "模型")}</h2>
          <Field label={t("provider", "Provider")} value={str("modelProvider")} field="modelProvider" />
          <Field label={t("endpoint", "Endpoint")} value={str("modelEndpoint")} field="modelEndpoint" />
          <Field label={t("modelName", "模型名")} value={str("modelName")} field="modelName" />
          <Field label={t("maxTokens", "Max Tokens")} value={str("modelMaxTokens")} field="modelMaxTokens" />
          <Check label={t("enableStreaming", "启用流式")} checked={bool("enableStreaming")} field="enableStreaming" />
          <SecretField
            label="API Key"
            which="model"
            hint={t(
              "apiKeyHint",
              "API Key 使用 Windows DPAPI 保存在本机。已保存时显示 *****，留空保存则沿用已有密钥。"
            )}
            secrets={state.secrets}
          />
        </section>

        <section className="native-card">
          <h2>{t("settingsUi", "界面")}</h2>
          <div className="native-field">
            <label>{t("language", "语言")}</label>
            <select
              value={str("language")}
              onChange={(e) => void ipcClient.invoke("settings.setLanguage", { language: e.target.value })}
            >
              {(state.languageOptions ?? []).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </select>
          </div>
          <div className="native-field">
            <label>{t("terminalShell", "终端 Shell")}</label>
            <select
              value={str("terminalShell")}
              onChange={(e) => patch({ terminalShell: e.target.value })}
            >
              {(state.terminalShellOptions ?? []).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </select>
          </div>
        </section>

        <section className="native-card">
          <h2>{t("settingsEmbedding", "知识库 Embedding")}</h2>
          <Field label="Endpoint" value={str("embeddingEndpoint")} field="embeddingEndpoint" />
          <Field label={t("model", "模型")} value={str("embeddingModel")} field="embeddingModel" />
          <Field label={t("dimension", "维度")} value={str("embeddingDimension")} field="embeddingDimension" />
          <Field label={t("batchSize", "批大小")} value={str("embeddingBatchSize")} field="embeddingBatchSize" />
          <Field label={t("chunkTarget", "Chunk 目标字数")} value={str("chunkTargetChars")} field="chunkTargetChars" />
          <Field label={t("chunkOverlap", "Chunk 重叠")} value={str("chunkOverlapChars")} field="chunkOverlapChars" />
          <Field label="TopK" value={str("searchTopK")} field="searchTopK" />
          <Field label="MinScore" value={str("searchMinScore")} field="searchMinScore" />
          <SecretField label="Embedding API Key" which="embedding" secrets={state.secrets} />
        </section>

        <section className="native-card">
          <h2>TTS</h2>
          <Check label={t("enabled", "启用")} checked={bool("ttsEnabled")} field="ttsEnabled" />
          <Field label="Endpoint" value={str("ttsEndpoint")} field="ttsEndpoint" />
          <Field label={t("modelName", "模型名")} value={str("ttsModelName")} field="ttsModelName" />
          <div className="native-field">
            <label>{t("voice", "音色")}</label>
            <input value={str("ttsVoice")} readOnly />
          </div>
          <Field label={t("speed", "语速")} value={str("ttsSpeed")} field="ttsSpeed" />
          <Field
            label={t("instructions", "风格指令")}
            hint={t("ttsInstructionsHint", "如「用温柔而欢快的语气」。留空则不发送该字段。")}
            value={str("ttsInstructions")}
            field="ttsInstructions"
            multiline
          />
          <SecretField label="TTS API Key" which="tts" secrets={state.secrets} />
        </section>

        <section className="native-card">
          <h2>{t("settingsMemory", "记忆")}</h2>
          <Field label="Max Tokens" value={str("memoryMaxTokens")} field="memoryMaxTokens" />
          <Field label={t("retentionDays", "保留天数")} value={str("memoryDailyRetentionDays")} field="memoryDailyRetentionDays" />
          <Field
            label={t("consolidationGap", "合并间隔(分钟)")}
            value={str("memoryConsolidationGapMinutes")}
            field="memoryConsolidationGapMinutes"
          />
        </section>

        <section className="native-card">
          <h2>{t("settingsProfile", "习惯画像")}</h2>
          <Check label={t("enabled", "启用")} checked={bool("profileEnabled")} field="profileEnabled" />
          <div className="native-field">
            <label>{t("profileBackend", "存储后端")}</label>
            <select
              value={str("profileBackend")}
              onChange={(e) => patch({ profileBackend: e.target.value })}
            >
              {(state.profileBackendOptions ?? []).map((o) => (
                <option key={o.value} value={o.value} disabled={o.disabled}>
                  {o.label}
                </option>
              ))}
            </select>
          </div>
          <Field label={t("userMaxChars", "USER 字数上限")} value={str("profileUserMaxChars")} field="profileUserMaxChars" />
          <Field
            label={t("lessonsMaxChars", "LESSONS 字数上限")}
            value={str("profileLessonsMaxChars")}
            field="profileLessonsMaxChars"
          />
          <p className="skillhub-card-meta">{str("profileDirectoryPath")}</p>
          <div className="native-field-row">
            <button
              type="button"
              className="native-btn"
              disabled={!bool("canClearProfile")}
              onClick={() => void ipcClient.invoke("settings.clearProfileUser")}
            >
              {t("clearUser", "清空 USER")}
            </button>
            <button
              type="button"
              className="native-btn"
              disabled={!bool("canClearProfile")}
              onClick={() => void ipcClient.invoke("settings.clearProfileLessons")}
            >
              {t("clearLessons", "清空 LESSONS")}
            </button>
          </div>
          {str("profileStatus") ? <p className="skillhub-card-meta">{str("profileStatus")}</p> : null}
        </section>

        <section className="native-card">
          <h2>{t("settingsCompaction", "上下文压缩")}</h2>
          <Check label={t("enabled", "启用")} checked={bool("compactionEnabled")} field="compactionEnabled" />
          <Check
            label={t("dynamicCompaction", "动态压缩")}
            checked={bool("dynamicCompactionEnabled")}
            field="dynamicCompactionEnabled"
          />
          <Check
            label={t("historyHygiene", "历史卫生")}
            checked={bool("requestHistoryHygieneEnabled")}
            field="requestHistoryHygieneEnabled"
          />
          <Check label={t("toolStorm", "Tool Storm")} checked={bool("toolStormEnabled")} field="toolStormEnabled" />
          <Field label={t("contextWindow", "上下文窗口")} value={str("contextWindowTokens")} field="contextWindowTokens" />
          <Field label={t("toolStormThreshold", "Tool Storm 阈值")} value={str("toolStormThreshold")} field="toolStormThreshold" />
          <Field label={t("maxScreenshots", "截图上限")} value={str("maxToolScreenshots")} field="maxToolScreenshots" />
        </section>

        <section className="native-card">
          <h2>MCP Search</h2>
          <Check label={t("enabled", "启用")} checked={bool("mcpSearchEnabled")} field="mcpSearchEnabled" />
          <Field label={t("mode", "模式")} value={str("mcpSearchMode")} field="mcpSearchMode" />
          <Field
            label={t("autoToolCount", "自动工具数阈值")}
            value={str("mcpAutoThresholdToolCount")}
            field="mcpAutoThresholdToolCount"
          />
          <Field
            label={t("autoSchemaChars", "自动 Schema 字数阈值")}
            value={str("mcpAutoThresholdSchemaChars")}
            field="mcpAutoThresholdSchemaChars"
          />
        </section>

        <section className="native-card">
          <h2>{t("settingsTraining", "训练数据")}</h2>
          <Check label={t("enabled", "启用")} checked={bool("trainingEnabled")} field="trainingEnabled" />
          <Check
            label={t("captureSuccess", "成功回合")}
            checked={bool("captureSuccessfulTurns")}
            field="captureSuccessfulTurns"
            disabled={!bool("trainingEnabled")}
          />
          <Check
            label={t("captureFailed", "失败回合")}
            checked={bool("captureFailedTurns")}
            field="captureFailedTurns"
            disabled={!bool("trainingEnabled")}
          />
          <Check
            label={t("captureSft", "Session SFT")}
            checked={bool("captureSessionSft")}
            field="captureSessionSft"
            disabled={!bool("trainingEnabled")}
          />
          <Check
            label={t("captureAttempts", "Attempts")}
            checked={bool("captureAttempts")}
            field="captureAttempts"
            disabled={!bool("trainingEnabled")}
          />
          <Check
            label={t("redactSecrets", "脱敏密钥")}
            checked={bool("redactSecrets")}
            field="redactSecrets"
            disabled={!bool("trainingEnabled")}
          />
        </section>

        <section className="native-card">
          <h2>Computer Use</h2>
          <Field label={t("screenshotEdge", "截图最长边")} value={str("cuScreenshotLongestEdge")} field="cuScreenshotLongestEdge" />
          <Field label="JPEG Quality" value={str("cuScreenshotJpegQuality")} field="cuScreenshotJpegQuality" />
          <Field label={t("treeDepth", "树深度")} value={str("cuDefaultMaxTreeDepth")} field="cuDefaultMaxTreeDepth" />
          <Field label={t("maxNodes", "最大节点")} value={str("cuDefaultMaxNodes")} field="cuDefaultMaxNodes" />
          <Field label={t("settleInterval", "Settle 间隔 ms")} value={str("cuSettleSampleIntervalMs")} field="cuSettleSampleIntervalMs" />
          <Field label={t("settleSamples", "Settle 采样数")} value={str("cuSettleMinimumSamples")} field="cuSettleMinimumSamples" />
          <Field label={t("uiaTimeout", "UIA 超时 ms")} value={str("cuUiaCallTimeoutMs")} field="cuUiaCallTimeoutMs" />
          <Field label={t("overlayDelay", "Overlay 延迟 ms")} value={str("cuOverlayHideDelayMs")} field="cuOverlayHideDelayMs" />
          <Field label={t("uiTreeRetention", "历史 UI 树保留")} value={str("cuHistoryUiTreeRetention")} field="cuHistoryUiTreeRetention" />
          <Field
            label={t("screenshotRetention", "截图保留分钟")}
            value={str("cuScreenshotRetentionMinutes")}
            field="cuScreenshotRetentionMinutes"
          />
          <Check
            label={t("pruneUiTree", "裁剪历史 UI 树")}
            checked={bool("cuPruneHistoricalUiTree")}
            field="cuPruneHistoricalUiTree"
          />
          <Check
            label={t("skipKeyboardScreenshot", "键盘动作跳过截图")}
            checked={bool("cuSkipScreenshotForKeyboard")}
            field="cuSkipScreenshotForKeyboard"
          />
        </section>
      </div>

      <footer className="native-footer">
        <span className="skillhub-card-meta">{str("settingsStatus")}</span>
        <button
          type="button"
          className="native-btn native-btn-primary"
          onClick={() => void saveSettings()}
        >
          {t("save", "保存")}
        </button>
      </footer>
    </div>
  );
}
