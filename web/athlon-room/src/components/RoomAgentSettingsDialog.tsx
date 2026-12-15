import { useEffect, useState } from "react";
import type {
  ReasoningEffort,
  RoomAgentCatalog,
  RoomAgentProfileData,
  RoomMemorySnapshot,
  RoomParticipationMode,
  RoomParticipationSettings,
} from "../types";
import { normalizeReasoningEffort, REASONING_OPTIONS, resolveReasoningOption } from "../lib/reasoning";
import { Modal } from "./Modal";

interface RoomAgentSettingsDialogProps {
  open: boolean;
  profile: RoomAgentProfileData | null;
  catalog: RoomAgentCatalog | null;
  participation: RoomParticipationSettings | null;
  memory: RoomMemorySnapshot | null;
  clearingMemory?: boolean;
  saving: boolean;
  error: string | null;
  onClose: () => void;
  onClearMemory?: () => void;
  onSave: (payload: {
    profile: RoomAgentProfileData;
    participation: RoomParticipationSettings;
  }) => void;
}

const defaultParticipation = (): RoomParticipationSettings => ({
  mode: "on_call",
  proactivity: 20,
  requireMention: true,
  debounceMs: 1200,
  minIntervalSeconds: 30,
  maxReplyChars: 500,
  allowHumor: false,
  autoSummarizeOnIdleMinutes: 0,
  idleSummarizeMinMessages: 4,
});

function toggle(list: string[], name: string, checked: boolean): string[] {
  const next = new Set(list.map((x) => x.trim()).filter(Boolean));
  if (checked) next.add(name);
  else next.delete(name);
  return [...next];
}

function isBrowserTool(name: string): boolean {
  return name.trim().toLowerCase().startsWith("browser_");
}

function CheckboxGroup({
  title,
  items,
  selected,
  onToggle,
  emptyHint,
}: {
  title: string;
  items: string[];
  selected: string[];
  onToggle: (name: string, checked: boolean) => void;
  emptyHint: string;
}) {
  const selectedSet = new Set(selected.map((x) => x.toLowerCase()));
  return (
    <section className="mb-5 last:mb-0">
      <h3 className="mb-2 text-sm font-semibold text-slate-900 dark:text-zinc-100">{title}</h3>
      {items.length === 0 ? (
        <p className="text-xs text-slate-500 dark:text-zinc-400">{emptyHint}</p>
      ) : (
        <div className="grid gap-2 sm:grid-cols-2">
          {items.map((name) => {
            const checked = selectedSet.has(name.toLowerCase());
            return (
              <label
                key={name}
                className="flex cursor-pointer items-center gap-2 rounded-2xl border border-slate-200 bg-slate-50 px-3 py-2.5 text-sm text-slate-700 transition hover:border-sky-200 hover:bg-sky-50/60 dark:border-zinc-700 dark:bg-zinc-800 dark:text-zinc-200 dark:hover:border-sky-500/40 dark:hover:bg-sky-500/10"
              >
                <input
                  type="checkbox"
                  className="checkbox checkbox-sm checkbox-info"
                  checked={checked}
                  onChange={(e) => onToggle(name, e.target.checked)}
                />
                <span className="min-w-0 truncate">{name}</span>
              </label>
            );
          })}
        </div>
      )}
    </section>
  );
}

const modeHints: Record<string, string> = {
  on_call: "仅在被 @agent / @athlon 时回复（与旧行为一致）",
  teammate: "相关技术话题可短回；闲聊默认沉默",
  facilitator: "偏总结与澄清，仍避免刷屏",
  observer: "只旁听，从不主动发言",
};

export function RoomAgentSettingsDialog({
  open,
  profile,
  catalog,
  participation,
  memory,
  clearingMemory,
  saving,
  error,
  onClose,
  onClearMemory,
  onSave,
}: RoomAgentSettingsDialogProps) {
  const [draft, setDraft] = useState<RoomAgentProfileData>({
    toolAllowList: [],
    skillNames: [],
    mcpServerNames: [],
    reasoningEffort: "high",
  });
  const [partDraft, setPartDraft] = useState<RoomParticipationSettings>(defaultParticipation);

  useEffect(() => {
    if (!open || !profile) return;
    setDraft({
      toolAllowList: [...profile.toolAllowList],
      skillNames: [...profile.skillNames],
      mcpServerNames: [...profile.mcpServerNames],
      reasoningEffort: normalizeReasoningEffort(profile.reasoningEffort),
    });
  }, [open, profile]);

  useEffect(() => {
    if (!open) return;
    setPartDraft(
      participation
        ? {
            ...defaultParticipation(),
            ...participation,
            autoSummarizeOnIdleMinutes: participation.autoSummarizeOnIdleMinutes ?? 0,
            idleSummarizeMinMessages: participation.idleSummarizeMinMessages ?? 4,
          }
        : defaultParticipation(),
    );
  }, [open, participation]);

  const allTools = catalog?.tools ?? [];
  const baseCatalog = allTools.filter((t) => !isBrowserTool(t));
  const browserCatalog = allTools.filter(isBrowserTool);
  const mode = (partDraft.mode || "on_call") as RoomParticipationMode;
  const mentionLocked = mode === "on_call" || mode === "observer";
  const facilitator = mode === "facilitator";
  const topicTitle = memory?.topic?.title?.trim() || "";
  const topicOpen = (memory?.topic?.openQuestions ?? []).filter(Boolean);
  const topicConsensus = memory?.topic?.lastConsensus?.trim() || "";
  const reasoningEffort = normalizeReasoningEffort(draft.reasoningEffort);
  const reasoningMeta = resolveReasoningOption(reasoningEffort);

  const toggleTool = (name: string, checked: boolean) =>
    setDraft((prev) => ({
      ...prev,
      toolAllowList: toggle(prev.toolAllowList, name, checked),
    }));

  const setReasoningEffort = (effort: ReasoningEffort) =>
    setDraft((prev) => ({
      ...prev,
      reasoningEffort: effort,
    }));

  return (
    <Modal
      open={open}
      title="Agent 能力"
      wide
      onClose={onClose}
      footer={
        <>
          <button
            type="button"
            className="rounded-xl px-4 py-2 text-sm text-slate-600 transition hover:bg-slate-100 dark:text-zinc-300 dark:hover:bg-zinc-800"
            onClick={onClose}
            disabled={saving}
          >
            取消
          </button>
          <button
            type="button"
            className="rounded-xl bg-sky-600 px-4 py-2 text-sm font-medium text-white transition hover:bg-sky-700 disabled:opacity-50"
            disabled={saving || !catalog}
            onClick={() =>
              onSave({
                profile: draft,
                participation: {
                  ...partDraft,
                  requireMention: mentionLocked ? true : partDraft.requireMention,
                },
              })
            }
          >
            {saving ? "保存中…" : "保存"}
          </button>
        </>
      }
    >
      <section className="mb-6 rounded-2xl border border-slate-200 bg-slate-50/80 p-4 dark:border-zinc-700 dark:bg-zinc-900/50">
        <h3 className="mb-1 text-sm font-semibold text-slate-900 dark:text-zinc-100">参与方式</h3>
        <p className="mb-3 text-xs text-slate-500 dark:text-zinc-400">
          控制 Athlon 何时像群友一样插话。默认「待命」与旧版一致。
        </p>

        <label className="mb-3 block text-sm text-slate-700 dark:text-zinc-200">
          <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">模式</span>
          <select
            className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm dark:border-zinc-600 dark:bg-zinc-800"
            value={mode}
            onChange={(e) =>
              setPartDraft((prev) => {
                const nextMode = e.target.value;
                const next: RoomParticipationSettings = {
                  ...prev,
                  mode: nextMode,
                  requireMention:
                    nextMode === "on_call" || nextMode === "observer"
                      ? true
                      : prev.requireMention,
                };
                if (nextMode === "facilitator" && (prev.autoSummarizeOnIdleMinutes ?? 0) <= 0) {
                  next.autoSummarizeOnIdleMinutes = 10;
                }
                if (nextMode !== "facilitator") {
                  next.autoSummarizeOnIdleMinutes = 0;
                }
                return next;
              })
            }
          >
            <option value="on_call">待命（On Call）</option>
            <option value="teammate">队友（Teammate）</option>
            <option value="facilitator">主持（Facilitator）</option>
            <option value="observer">旁听（Observer）</option>
          </select>
          <span className="mt-1 block text-xs text-slate-400 dark:text-zinc-500">
            {modeHints[mode] ?? ""}
          </span>
        </label>

        <label className="mb-3 block text-sm text-slate-700 dark:text-zinc-200">
          <span className="mb-1 flex items-center justify-between text-xs font-medium text-slate-500 dark:text-zinc-400">
            <span>主动程度</span>
            <span>{partDraft.proactivity}</span>
          </span>
          <input
            type="range"
            min={0}
            max={100}
            value={partDraft.proactivity}
            disabled={mode === "on_call" || mode === "observer"}
            onChange={(e) =>
              setPartDraft((prev) => ({ ...prev, proactivity: Number(e.target.value) }))
            }
            className="range range-xs range-info w-full disabled:opacity-40"
          />
        </label>

        <label className="mb-3 flex cursor-pointer items-center gap-2 text-sm text-slate-700 dark:text-zinc-200">
          <input
            type="checkbox"
            className="checkbox checkbox-sm checkbox-info"
            checked={mentionLocked ? true : partDraft.requireMention}
            disabled={mentionLocked}
            onChange={(e) =>
              setPartDraft((prev) => ({ ...prev, requireMention: e.target.checked }))
            }
          />
          仅在被 @agent / @athlon 时回复
        </label>

        <div className="grid gap-3 sm:grid-cols-2">
          <label className="block text-sm text-slate-700 dark:text-zinc-200">
            <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">
              防抖（毫秒）
            </span>
            <input
              type="number"
              min={0}
              max={15000}
              step={100}
              className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm dark:border-zinc-600 dark:bg-zinc-800"
              value={partDraft.debounceMs}
              onChange={(e) =>
                setPartDraft((prev) => ({ ...prev, debounceMs: Number(e.target.value) || 0 }))
              }
            />
          </label>
          <label className="block text-sm text-slate-700 dark:text-zinc-200">
            <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">
              主动发言最短间隔（秒）
            </span>
            <input
              type="number"
              min={0}
              max={3600}
              className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm dark:border-zinc-600 dark:bg-zinc-800"
              value={partDraft.minIntervalSeconds}
              onChange={(e) =>
                setPartDraft((prev) => ({
                  ...prev,
                  minIntervalSeconds: Number(e.target.value) || 0,
                }))
              }
            />
          </label>
          <label className="block text-sm text-slate-700 dark:text-zinc-200">
            <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">
              轻量回复字数上限
            </span>
            <input
              type="number"
              min={80}
              max={4000}
              className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm dark:border-zinc-600 dark:bg-zinc-800"
              value={partDraft.maxReplyChars}
              onChange={(e) =>
                setPartDraft((prev) => ({ ...prev, maxReplyChars: Number(e.target.value) || 500 }))
              }
            />
          </label>
          <label className="flex items-end gap-2 pb-2 text-sm text-slate-700 dark:text-zinc-200">
            <input
              type="checkbox"
              className="checkbox checkbox-sm checkbox-info"
              checked={partDraft.allowHumor}
              onChange={(e) =>
                setPartDraft((prev) => ({ ...prev, allowHumor: e.target.checked }))
              }
            />
            允许轻松语气
          </label>
        </div>

        <div className="mt-3 grid gap-3 sm:grid-cols-2">
          <label className="block text-sm text-slate-700 dark:text-zinc-200">
            <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">
              空闲自动总结（分钟，0=关）
            </span>
            <input
              type="number"
              min={0}
              max={1440}
              disabled={!facilitator}
              className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm disabled:opacity-40 dark:border-zinc-600 dark:bg-zinc-800"
              value={partDraft.autoSummarizeOnIdleMinutes}
              onChange={(e) =>
                setPartDraft((prev) => ({
                  ...prev,
                  autoSummarizeOnIdleMinutes: Number(e.target.value) || 0,
                }))
              }
            />
            <span className="mt-1 block text-xs text-slate-400 dark:text-zinc-500">
              仅主持模式可用。总结后若无人续聊，不会再自动总结。
            </span>
          </label>
          <label className="block text-sm text-slate-700 dark:text-zinc-200">
            <span className="mb-1 block text-xs font-medium text-slate-500 dark:text-zinc-400">
              总结前最少人类消息数
            </span>
            <input
              type="number"
              min={1}
              max={100}
              disabled={!facilitator}
              className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-sm disabled:opacity-40 dark:border-zinc-600 dark:bg-zinc-800"
              value={partDraft.idleSummarizeMinMessages}
              onChange={(e) =>
                setPartDraft((prev) => ({
                  ...prev,
                  idleSummarizeMinMessages: Number(e.target.value) || 1,
                }))
              }
            />
          </label>
        </div>
      </section>

      <section className="mb-6 rounded-2xl border border-slate-200 bg-slate-50/80 p-4 dark:border-zinc-700 dark:bg-zinc-900/50">
        <div className="mb-2 flex items-center justify-between gap-2">
          <h3 className="text-sm font-semibold text-slate-900 dark:text-zinc-100">当前议题记忆</h3>
          {onClearMemory ? (
            <button
              type="button"
              className="rounded-lg px-2.5 py-1 text-xs text-rose-600 transition hover:bg-rose-50 disabled:opacity-50 dark:text-rose-300 dark:hover:bg-rose-950/40"
              disabled={clearingMemory || saving}
              onClick={onClearMemory}
            >
              {clearingMemory ? "清空中…" : "清空记忆"}
            </button>
          ) : null}
        </div>
        {topicTitle || topicConsensus || topicOpen.length > 0 ? (
          <div className="space-y-1 text-sm text-slate-600 dark:text-zinc-300">
            {topicTitle ? (
              <p>
                <span className="text-slate-400">议题：</span>
                {topicTitle}
              </p>
            ) : null}
            {topicConsensus ? (
              <p>
                <span className="text-slate-400">共识：</span>
                {topicConsensus}
              </p>
            ) : null}
            {topicOpen.length > 0 ? (
              <p>
                <span className="text-slate-400">未决：</span>
                {topicOpen.slice(0, 3).join(" · ")}
              </p>
            ) : null}
          </div>
        ) : (
          <p className="text-xs text-slate-400 dark:text-zinc-500">暂无议题摘要，讨论后会自动积累。</p>
        )}
      </section>

      <section className="mb-6 rounded-2xl border border-slate-200 bg-slate-50/80 p-4 dark:border-zinc-700 dark:bg-zinc-900/50">
        <h3 className="mb-1 text-sm font-semibold text-slate-900 dark:text-zinc-100">推理能力</h3>
        <p className="mb-3 text-xs text-slate-500 dark:text-zinc-400">
          为本房间的 @agent 设定默认推理深度。建房后可随时在此调整，不在输入框切换。
        </p>
        <div className="grid gap-2 sm:grid-cols-2">
          {REASONING_OPTIONS.map((option) => {
            const selected = option.id === reasoningEffort;
            return (
              <button
                key={option.id}
                type="button"
                className={`rounded-2xl border px-3 py-2.5 text-left transition ${
                  selected
                    ? "border-orange-400 bg-orange-500/15 text-orange-700 dark:border-orange-500/50 dark:text-orange-200"
                    : "border-slate-200 bg-white text-slate-700 hover:border-orange-200 hover:bg-orange-50/50 dark:border-zinc-700 dark:bg-zinc-800 dark:text-zinc-200 dark:hover:border-orange-500/40 dark:hover:bg-orange-500/10"
                }`}
                onClick={() => setReasoningEffort(option.id)}
              >
                <div className="text-sm font-semibold">{option.label}</div>
                <div className="mt-0.5 text-xs opacity-70">{option.description}</div>
              </button>
            );
          })}
        </div>
        <p className="mt-2 text-xs text-slate-400 dark:text-zinc-500">
          当前：{reasoningMeta.label} · {reasoningMeta.description}
        </p>
      </section>

      <p className="mb-4 text-slate-500 dark:text-zinc-400">
        为本房间配置 @agent 可用的 Tools、Skills 与 MCP。各房间互相独立。
      </p>

      <CheckboxGroup
        title="Tools"
        items={baseCatalog}
        selected={draft.toolAllowList}
        emptyHint="暂无可用工具"
        onToggle={toggleTool}
      />

      <CheckboxGroup
        title="浏览器 Tools"
        items={browserCatalog}
        selected={draft.toolAllowList}
        emptyHint="暂无浏览器工具"
        onToggle={toggleTool}
      />
      <p className="-mt-2 mb-4 text-xs text-slate-400 dark:text-zinc-500">
        需先勾选 browser_navigate 打开页面后，ARIA / 网络 / 截图等工具才能在同轮后续步骤使用。
      </p>

      <CheckboxGroup
        title="Skills"
        items={(catalog?.skills ?? []).map((s) => s.name)}
        selected={draft.skillNames}
        emptyHint="暂无已安装 Skill"
        onToggle={(name, checked) =>
          setDraft((prev) => ({
            ...prev,
            skillNames: toggle(prev.skillNames, name, checked),
          }))
        }
      />
      <p className="-mt-2 mb-4 text-xs text-slate-400 dark:text-zinc-500">
        勾选后将自动带上 load_skill_through_path，@agent 可直接加载这些 Skill。
      </p>

      <CheckboxGroup
        title="MCP"
        items={(catalog?.mcpServers ?? []).map((s) => s.name)}
        selected={draft.mcpServerNames}
        emptyHint="暂无已配置的 MCP 服务"
        onToggle={(name, checked) =>
          setDraft((prev) => ({
            ...prev,
            mcpServerNames: toggle(prev.mcpServerNames, name, checked),
          }))
        }
      />

      {error ? <p className="mt-2 text-sm text-red-500">{error}</p> : null}
    </Modal>
  );
}
