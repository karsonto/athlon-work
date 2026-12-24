import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import {
  Bot,
  Box,
  Brain,
  Cpu,
  Info,
  Keyboard,
  Layers,
  Mic,
  Plug,
  RefreshCw,
  Search,
  Sparkles,
  UserRound,
  X,
  Zap,
} from "lucide-react";
import { REASONING_OPTIONS } from "@athlon/shared";
import { useDraggableDialog } from "../shell/useDraggableDialog";
import { ipcClient } from "../../protocol/ipc";
import { settingsStore, type SettingsStateSnapshot } from "./settingsStore";
import {
  applyUiFontSize,
  clampUiFontSize,
  UI_FONT_SIZE_DEFAULT,
  UI_FONT_SIZE_MAX,
  UI_FONT_SIZE_MIN,
} from "./uiFontSize";
import { t } from "../../utils/i18n";
import { ComputerUseGrantsPanel } from "./ComputerUseGrantsPanel";

type FieldKey = string;
type SectionId =
  | "model"
  | "ui"
  | "embedding"
  | "tts"
  | "memory"
  | "profile"
  | "compaction"
  | "mcp"
  | "training"
  | "computerUse"
  | "power"
  | "updates"
  | "about";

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
  flushChain = flushChain.then(async () => {
    await Promise.all(work);
    await ipcClient.invoke("settings.save").catch(() => {});
  });
  return flushChain;
}

function patch(fields: Record<string, unknown>) {
  for (const [key, value] of Object.entries(fields)) queueField(key, value);
  void flushPending();
}

function Field({
  label,
  value,
  field,
  hint,
  multiline = false,
  disabled = false,
}: {
  label: string;
  value: string | number | undefined;
  field: FieldKey;
  hint?: string;
  multiline?: boolean;
  disabled?: boolean;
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
    if (disabled) return;
    localRef.current = next;
    setLocal(next);
    queueField(field, next);
  };

  const commit = () => {
    if (disabled) return;
    queueField(field, localRef.current);
    void flushPending();
  };

  return (
    <div className={`native-field${disabled ? " is-disabled" : ""}`}>
      <label>{label}</label>
      {multiline ? (
        <textarea
          value={local}
          disabled={disabled}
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
          disabled={disabled}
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
  hint,
}: {
  label: string;
  checked: boolean;
  field: FieldKey;
  disabled?: boolean;
  hint?: string;
}) {
  return (
    <div className={`native-check-wrap${disabled ? " is-disabled" : ""}`}>
      <label className={`native-check${disabled ? " is-disabled" : ""}`}>
        <input
          type="checkbox"
          checked={checked}
          disabled={disabled}
          onChange={(e) => patch({ [field]: e.target.checked })}
        />
        <span>{label}</span>
      </label>
      {hint ? <p className="native-hint">{hint}</p> : null}
    </div>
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
  const entry = secrets?.[which];
  const hasStored = Boolean(entry?.hasStored);
  const [local, setLocal] = useState("");
  const [revealed, setRevealed] = useState("");

  useEffect(() => {
    setLocal("");
    setRevealed("");
  }, [which, hasStored]);

  return (
    <div className="native-field">
      <label>{label}</label>
      <div className="native-field-row">
        <input
          type="password"
          value={local}
          placeholder={hasStored ? "*****" : ""}
          onChange={(e) => {
            setLocal(e.target.value);
            queueSecret(which, e.target.value);
          }}
          onBlur={() => void flushPending()}
        />
        <button
          type="button"
          className="native-btn"
          disabled={!hasStored}
          onClick={() => {
            void ipcClient
              .invoke<{ revealed?: boolean; value?: string }>("settings.revealSecret", { which })
              .then((res) => {
                if (res?.value) setRevealed(res.value);
              })
              .catch(() => {});
          }}
        >
          {t("reveal", "显示")}
        </button>
      </div>
      {revealed ? <p className="native-hint mono">{revealed}</p> : null}
      {hint ? <p className="native-hint">{hint}</p> : null}
    </div>
  );
}

const SECTIONS: Array<{
  id: SectionId;
  labelKey: string;
  fallback: string;
  icon: typeof Box;
  keywords: string;
}> = [
  { id: "model", labelKey: "settingsModel", fallback: "模型", icon: Box, keywords: "model provider endpoint api" },
  { id: "ui", labelKey: "settingsUi", fallback: "界面", icon: Keyboard, keywords: "ui language terminal shell font 字体" },
  { id: "embedding", labelKey: "settingsEmbedding", fallback: "知识库 Embedding", icon: Layers, keywords: "embedding knowledge chunk" },
  { id: "tts", labelKey: "voice", fallback: "语音", icon: Mic, keywords: "tts voice audio" },
  { id: "memory", labelKey: "settingsMemory", fallback: "记忆", icon: Brain, keywords: "memory retention" },
  { id: "profile", labelKey: "settingsProfile", fallback: "习惯画像", icon: UserRound, keywords: "profile lessons user" },
  { id: "compaction", labelKey: "settingsCompaction", fallback: "上下文压缩", icon: Sparkles, keywords: "compaction context tool storm" },
  { id: "mcp", labelKey: "settingsMcp", fallback: "MCP", icon: Plug, keywords: "mcp search tools" },
  { id: "training", labelKey: "settingsTraining", fallback: "训练数据", icon: Bot, keywords: "training capture sft" },
  { id: "computerUse", labelKey: "settingsComputerUse", fallback: "Computer Use", icon: Cpu, keywords: "computer use screenshot uia" },
  { id: "power", labelKey: "settingsPower", fallback: "电源", icon: Zap, keywords: "power sleep wake awake lid 电源 睡眠 唤醒 合盖 常亮" },
  { id: "updates", labelKey: "settingsUpdates", fallback: "更新", icon: RefreshCw, keywords: "update upgrade install" },
  { id: "about", labelKey: "settingsAbout", fallback: "关于", icon: Info, keywords: "about version contact" },
];

function closeSettings() {
  void ipcClient.invoke("shell.navigateChat");
}

export function SettingsPage() {
  const state = useSyncExternalStore(
    settingsStore.subscribe,
    settingsStore.getSnapshot,
    settingsStore.getSnapshot
  );
  const [section, setSection] = useState<SectionId>("model");
  const [query, setQuery] = useState("");
  const [updateBusy, setUpdateBusy] = useState(false);
  const [updateMessage, setUpdateMessage] = useState<string | null>(null);
  const { dialogStyle, dragHandleProps } = useDraggableDialog(true);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<SettingsStateSnapshot>>("settings.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") settingsStore.mergeSnapshot(snap);
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") closeSettings();
    };
    const onDismiss = () => closeSettings();
    document.addEventListener("keydown", onKey);
    window.addEventListener("athlon:dismiss-overlays", onDismiss);
    return () => {
      document.removeEventListener("keydown", onKey);
      window.removeEventListener("athlon:dismiss-overlays", onDismiss);
    };
  }, []);

  const s = state as Record<string, unknown>;
  const str = (k: string) => String(s[k] ?? "");
  const bool = (k: string) => Boolean(s[k]);
  const about = (state.about ?? {}) as {
    productName?: string;
    version?: string;
    description?: string;
    contact?: string;
    logoUrl?: string;
  };

  const filteredSections = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return SECTIONS;
    return SECTIONS.filter((item) => {
      const label = t(item.labelKey, item.fallback).toLowerCase();
      return label.includes(q) || item.keywords.includes(q) || item.id.includes(q);
    });
  }, [query]);

  const activeMeta = SECTIONS.find((item) => item.id === section) ?? SECTIONS[0];
  const activeLabel = t(activeMeta.labelKey, activeMeta.fallback);

  const runCheckUpdate = async () => {
    setUpdateBusy(true);
    setUpdateMessage(null);
    try {
      const res = await ipcClient.invoke<{ ok?: boolean; message?: string }>("settings.checkUpdate");
      setUpdateMessage(res?.message || t("updateChecked", "已检查更新"));
    } catch (error) {
      setUpdateMessage(error instanceof Error ? error.message : String(error));
    } finally {
      setUpdateBusy(false);
    }
  };

  const renderSection = () => {
    switch (section) {
      case "model":
        return (
          <>
            <Field label={t("provider", "Provider")} value={str("modelProvider")} field="modelProvider" />
            <Field label={t("endpoint", "Endpoint")} value={str("modelEndpoint")} field="modelEndpoint" />
            <Field label={t("modelName", "模型名")} value={str("modelName")} field="modelName" />
            <Field label={t("maxTokens", "Max Tokens")} value={str("modelMaxTokens")} field="modelMaxTokens" />
            <Check label={t("enableStreaming", "启用流式")} checked={bool("enableStreaming")} field="enableStreaming" />
            <div className="native-field">
              <label>{t("reasoningEffort", "推理强度")}</label>
              <select
                value={str("modelReasoningEffort") || "high"}
                onChange={(e) => patch({ modelReasoningEffort: e.target.value })}
              >
                {REASONING_OPTIONS.map((option) => (
                  <option key={option.id} value={option.id}>
                    {option.label} — {option.description}
                  </option>
                ))}
              </select>
              <p className="native-hint">
                {t(
                  "reasoningEffortHint",
                  "SGLang / DeepSeek / Qwen 会生效（含 athlon-coder 等别名）；OpenAI / Claude 等会自动忽略。"
                )}
              </p>
            </div>
            <SecretField
              label="API Key"
              which="model"
              hint={t(
                "apiKeyHint",
                "API Key 使用 Windows DPAPI 保存在本机。已保存时显示 *****，留空保存则沿用已有密钥。"
              )}
              secrets={state.secrets}
            />
          </>
        );
      case "ui": {
        const fontMin = Number(s.fontSizeMin) || UI_FONT_SIZE_MIN;
        const fontMax = Number(s.fontSizeMax) || UI_FONT_SIZE_MAX;
        const fontSize = clampUiFontSize(s.fontSize ?? UI_FONT_SIZE_DEFAULT);
        return (
          <>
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
              <select value={str("terminalShell")} onChange={(e) => patch({ terminalShell: e.target.value })}>
                {(state.terminalShellOptions ?? []).map((o) => (
                  <option key={o.value} value={o.value}>
                    {o.label}
                  </option>
                ))}
              </select>
            </div>
            <div className="native-field">
              <label className="native-range-label">
                <span>{t("uiFontSize", "页面字体")}</span>
                <span className="native-range-value">{fontSize}px</span>
              </label>
              <input
                className="native-range"
                type="range"
                min={fontMin}
                max={fontMax}
                step={1}
                value={fontSize}
                aria-label={t("uiFontSize", "页面字体")}
                onInput={(e) => {
                  // Live preview while dragging (zoom + label), persist on change.
                  const next = clampUiFontSize((e.target as HTMLInputElement).value);
                  applyUiFontSize(next);
                  settingsStore.mergeSnapshot({ fontSize: next });
                }}
                onChange={(e) => {
                  const next = clampUiFontSize(e.target.value);
                  applyUiFontSize(next);
                  settingsStore.mergeSnapshot({ fontSize: next });
                  patch({ fontSize: next });
                }}
              />
              <p className="native-hint">
                {t("uiFontSizeHint", "左右滑动即可调整；松手后写入配置，立刻作用于聊天与设置页。")}
              </p>
            </div>
            <Check
              label={t("autoExpandRunningTools", "运行中的工具自动展开")}
              checked={Boolean(s.autoExpandRunningTools)}
              field="autoExpandRunningTools"
              hint={t(
                "autoExpandRunningToolsHint",
                "开启后，正在运行的命令与文件写入会实时展开显示输出；关闭时默认折叠，需要时手动点开。切换会话或重新打开聊天后生效。"
              )}
            />
          </>
        );
      }
      case "embedding":
        return (
          <>
            <Field label="Endpoint" value={str("embeddingEndpoint")} field="embeddingEndpoint" />
            <Field label={t("model", "模型")} value={str("embeddingModel")} field="embeddingModel" />
            <Field label={t("dimension", "维度")} value={str("embeddingDimension")} field="embeddingDimension" />
            <Field label={t("batchSize", "批大小")} value={str("embeddingBatchSize")} field="embeddingBatchSize" />
            <Field label={t("chunkTarget", "Chunk 目标字数")} value={str("chunkTargetChars")} field="chunkTargetChars" />
            <Field label={t("chunkOverlap", "Chunk 重叠")} value={str("chunkOverlapChars")} field="chunkOverlapChars" />
            <Field label="TopK" value={str("searchTopK")} field="searchTopK" />
            <Field label="MinScore" value={str("searchMinScore")} field="searchMinScore" />
            <SecretField label="Embedding API Key" which="embedding" secrets={state.secrets} />
          </>
        );
      case "tts":
        return (
          <>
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
          </>
        );
      case "memory":
        return (
          <>
            <Field label="Max Tokens" value={str("memoryMaxTokens")} field="memoryMaxTokens" />
            <Field
              label={t("retentionDays", "保留天数")}
              value={str("memoryDailyRetentionDays")}
              field="memoryDailyRetentionDays"
            />
            <Field
              label={t("consolidationGap", "合并间隔(分钟)")}
              value={str("memoryConsolidationGapMinutes")}
              field="memoryConsolidationGapMinutes"
            />
          </>
        );
      case "profile":
        return (
          <>
            <Check label={t("enabled", "启用")} checked={bool("profileEnabled")} field="profileEnabled" />
            <div className="native-field">
              <label>{t("profileBackend", "存储后端")}</label>
              <select value={str("profileBackend")} onChange={(e) => patch({ profileBackend: e.target.value })}>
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
          </>
        );
      case "compaction": {
        const dynamicOn = bool("dynamicCompactionEnabled");
        return (
          <>
            <Check
              label={t("enabled", "启用主动压缩")}
              checked={bool("compactionEnabled")}
              field="compactionEnabled"
              hint={t(
                "compactionEnabledHint",
                "关闭后跳过利用率触发的主动压缩；Overflow / 手动压缩仍可用"
              )}
            />
            <Check
              label={t("dynamicCompaction", "按利用率触发")}
              checked={dynamicOn}
              field="dynamicCompactionEnabled"
              hint={t(
                "dynamicCompactionHint",
                "测得利用率达到目标时跑 CONTEXT CHECKPOINT；关闭后仅 Force / 手动"
              )}
            />
            <Field
              label={t("targetUtilization", "目标利用率 %")}
              value={str("compactTargetUtilizationPercent")}
              field="compactTargetUtilizationPercent"
              disabled={!dynamicOn}
              hint={t("targetUtilizationHint", "默认 80。触发阈值取 window×利用率 与 messageBudget−headroom 的较小值")}
            />
            <Field
              label={t("headroomTokens", "Headroom tokens")}
              value={str("compactHeadroomTokens")}
              field="compactHeadroomTokens"
              disabled={!dynamicOn}
              hint={t("headroomTokensHint", "默认 8192。压缩后预留增长空间，避免立刻再次触发")}
            />
            <Field
              label={t("compactionRetryLimit", "收敛重试次数")}
              value={str("compactionRetryLimit")}
              field="compactionRetryLimit"
              hint={t("compactionRetryLimitHint", "默认 1。首轮后若仍超阈值，再重测并多压最多 N 次")}
            />
            <Field
              label={t("contextWindow", "上下文窗口 tokens")}
              value={str("contextWindowTokens")}
              field="contextWindowTokens"
              hint={t("contextWindowHint", "预算与占用条以此为准；模型窗口不同时请改")}
            />
            <Check
              label={t("historyHygiene", "历史卫生")}
              checked={bool("requestHistoryHygieneEnabled")}
              field="requestHistoryHygieneEnabled"
              hint={t("historyHygieneHint", "出站 API 前裁剪历史工具结果（与 checkpoint 正交）")}
            />
            <Check label={t("toolStorm", "Tool Storm")} checked={bool("toolStormEnabled")} field="toolStormEnabled" />
            <Field
              label={t("toolStormThreshold", "Tool Storm 阈值")}
              value={str("toolStormThreshold")}
              field="toolStormThreshold"
            />
            <Field label={t("maxScreenshots", "截图上限")} value={str("maxToolScreenshots")} field="maxToolScreenshots" />
          </>
        );
      }
      case "mcp":
        return (
          <>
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
          </>
        );
      case "training":
        return (
          <>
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
          </>
        );
      case "computerUse":
        return (
          <>
            <ComputerUseGrantsPanel />
            <Check
              label={t("allowSystemInput", "允许系统键鼠（全桌面控制）")}
              checked={bool("cuAllowSystemInput")}
              field="cuAllowSystemInput"
              hint={t(
                "allowSystemInputHint",
                "开启后可用真实鼠标/键盘操作 Steam、游戏、CEF 等忽略后台消息的应用；仍优先后台点击，无效时自动升级"
              )}
            />
            <Check
              label={t("autoEscalateSystemInput", "后台无效时自动升级系统键鼠")}
              checked={bool("cuAutoEscalateSystemInput")}
              field="cuAutoEscalateSystemInput"
              disabled={!bool("cuAllowSystemInput")}
              hint={t(
                "autoEscalateSystemInputHint",
                "后台 PostMessage 声称成功但画面未变时，自动激活目标窗并改用系统输入再试一次"
              )}
            />
            <Check
              label={t("keepAgentForeground", "操作后把灵枢拉回前台")}
              checked={bool("cuKeepAgentInForeground")}
              field="cuKeepAgentInForeground"
              hint={t(
                "keepAgentForegroundHint",
                "系统键鼠步骤会跳过拉回，避免打断连续操作；纯后台步骤仍可拉回聊天窗"
              )}
            />
            <Field
              label={t("screenshotEdge", "截图最长边")}
              value={str("cuScreenshotLongestEdge")}
              field="cuScreenshotLongestEdge"
            />
            <Field label="JPEG Quality" value={str("cuScreenshotJpegQuality")} field="cuScreenshotJpegQuality" />
            <Field label={t("treeDepth", "树深度")} value={str("cuDefaultMaxTreeDepth")} field="cuDefaultMaxTreeDepth" />
            <Field label={t("maxNodes", "最大节点")} value={str("cuDefaultMaxNodes")} field="cuDefaultMaxNodes" />
            <Field
              label={t("settleInterval", "Settle 间隔 ms")}
              value={str("cuSettleSampleIntervalMs")}
              field="cuSettleSampleIntervalMs"
            />
            <Field
              label={t("settleSamples", "Settle 采样数")}
              value={str("cuSettleMinimumSamples")}
              field="cuSettleMinimumSamples"
            />
            <Field label={t("uiaTimeout", "UIA 超时 ms")} value={str("cuUiaCallTimeoutMs")} field="cuUiaCallTimeoutMs" />
            <Field
              label={t("overlayDelay", "Overlay 延迟 ms")}
              value={str("cuOverlayHideDelayMs")}
              field="cuOverlayHideDelayMs"
            />
            <Field
              label={t("uiTreeRetention", "历史 UI 树保留")}
              value={str("cuHistoryUiTreeRetention")}
              field="cuHistoryUiTreeRetention"
            />
            <Field
              label={t("screenshotRetention", "截图保留分钟")}
              value={str("cuScreenshotRetentionMinutes")}
              field="cuScreenshotRetentionMinutes"
            />
            <Check
              label={t("pruneUiTree", "裁剪历史 UI 树")}
              checked={bool("cuPruneHistoricalUiTree")}
              field="cuPruneHistoricalUiTree"
              hint={t(
                "pruneUiTreeHint",
                "较旧 computer_observe 的 ui_tree 换成摘要，只保留最近若干帧完整树。默认开启"
              )}
            />
            <Check
              label={t("skipKeyboardScreenshot", "键盘动作跳过截图")}
              checked={bool("cuSkipScreenshotForKeyboard")}
              field="cuSkipScreenshotForKeyboard"
            />
          </>
        );
      case "power":
        return (
          <>
            <Check
              label={t("keepAwakeWhileRunning", "Athlon 运行时保持唤醒")}
              checked={bool("keepAwakeWhileRunning")}
              field="keepAwakeWhileRunning"
            />
            <Check
              label={t("keepDisplayOn", "同时保持屏幕常亮")}
              checked={bool("keepDisplayOn")}
              field="keepDisplayOn"
              disabled={!bool("keepAwakeWhileRunning")}
            />
            <Check
              label={t("preventSleepOnLidClose", "合盖也不休眠（需管理员权限）")}
              checked={bool("preventSleepOnLidClose")}
              field="preventSleepOnLidClose"
              disabled={!bool("keepAwakeWhileRunning")}
            />
            <p className="native-hint">
              {t(
                "keepAwakeHint",
                "开启后 Athlon 会向 Windows 声明唤醒需求，避免空闲睡眠中断后台会话与定时任务。注意：它只能阻止进入睡眠，无法唤醒已经睡着的电脑。"
              )}
            </p>
            {bool("keepAwakeActive") ? (
              <p className="native-hint">{t("keepAwakeActive", "当前已生效：系统不会因空闲进入睡眠。")}</p>
            ) : null}
            {bool("preventSleepOnLidClose") && !bool("lidOverrideActive") && str("lidOverrideError") ? (
              <p className="native-hint is-warning">{str("lidOverrideError")}</p>
            ) : null}
          </>
        );
      case "updates":
        return (
          <div className="settings-about-panel">
            <p className="settings-about-desc">
              {t("settingsUpdatesHint", "检查灵枢更新，并在有新版本时安装。")}
            </p>
            <button
              type="button"
              className="native-btn native-btn-primary"
              disabled={updateBusy}
              onClick={() => void runCheckUpdate()}
            >
              <RefreshCw size={14} />
              {updateBusy
                ? t("updateChecking", "检查中…")
                : t("settingsCheckUpdate", "检查并安装更新")}
            </button>
            {updateMessage ? <p className="skillhub-card-meta">{updateMessage}</p> : null}
          </div>
        );
      case "about": {
        const cache = window.__chatAssets?.cache || "";
        const logoUrl =
          about.logoUrl || `https://athlon.chat.assets/app-icon-128.png${cache}`;
        return (
          <div className="settings-about-panel">
            <div className="settings-about-brand">
              <img
                className="settings-about-logo"
                src={logoUrl}
                alt=""
                width={56}
                height={56}
              />
              <div>
                <h3>{about.productName || "Lingshu Agent"}</h3>
                <p>Version {about.version || "—"}</p>
              </div>
            </div>
            <p className="settings-about-desc">
              {about.description || t("aboutDescription", "AI coding agent for your workspace.")}
            </p>
            <p className="settings-about-contact">
              {about.contact || t("aboutContact", "如有问题，请联系 FTD AMS 团队。")}
            </p>
          </div>
        );
      }
      default:
        return null;
    }
  };

  return (
    <div
      className="settings-modal"
      role="dialog"
      aria-modal="true"
      aria-label={t("settings", "设置")}
      data-testid="settings-page"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) closeSettings();
      }}
    >
      <div className="settings-dialog" style={dialogStyle}>
        <aside className="settings-nav">
          <div className="settings-nav-search">
            <Search size={14} />
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder={t("search", "Search")}
              aria-label={t("search", "Search")}
            />
          </div>
          <nav className="settings-nav-list">
            {filteredSections.map((item) => {
              const Icon = item.icon;
              const selected = item.id === section;
              return (
                <button
                  key={item.id}
                  type="button"
                  className={`settings-nav-item${selected ? " is-active" : ""}`}
                  onClick={() => setSection(item.id)}
                >
                  <Icon size={15} />
                  <span>{t(item.labelKey, item.fallback)}</span>
                </button>
              );
            })}
          </nav>
        </aside>

        <section className="settings-main">
          <header className="settings-main-header dialog-drag-handle" {...dragHandleProps}>
            <div className="settings-breadcrumb">
              <span>{t("settings", "Settings")}</span>
              <span className="settings-breadcrumb-sep">/</span>
              <strong>{activeLabel}</strong>
            </div>
            <button
              type="button"
              className="settings-close-btn"
              aria-label={t("close", "关闭")}
              onClick={closeSettings}
            >
              <X size={16} />
            </button>
          </header>
          <div className="settings-main-body">{renderSection()}</div>
        </section>
      </div>
    </div>
  );
}
