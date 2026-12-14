import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import { ipcClient } from "../../protocol/ipc";
import {
  teamsStore,
  type CapabilityKind,
  type CapabilityOption,
  type TeamMemberItem,
  type TeamsStateSnapshot,
} from "../../state/teamsStore";
import { t } from "../../utils/i18n";

const DIALOG_TIMEOUT_MS = 180_000;

const CAP_TABS: { id: CapabilityKind; label: string }[] = [
  { id: "tools", label: "工具" },
  { id: "skills", label: "Skills" },
  { id: "mcp", label: "MCP" },
  { id: "kb", label: "知识库" },
];

export function TeamsPage() {
  const state = useSyncExternalStore(
    teamsStore.subscribe,
    teamsStore.getSnapshot,
    teamsStore.getSnapshot
  );
  const rpc = useDebouncedRpc();
  const teamName = useRemoteField(state.editingTeamName);
  const teamDesc = useRemoteField(state.editingTeamDescription);
  const parallel = useRemoteField(String(state.editingMaxParallelWorkers ?? 1));
  const memberName = useRemoteField(state.editingMemberName);
  const memberAgentMd = useRemoteField(state.editingMemberAgentMd);
  const memberDesc = useRemoteField(state.editingMemberDescription);

  useEffect(() => {
    let cancelled = false;
    void ipcClient
      .invoke<Partial<TeamsStateSnapshot>>("teams.ensureLoaded", undefined, DIALOG_TIMEOUT_MS)
      .then((snap) => {
        if (!cancelled && snap && typeof snap === "object") teamsStore.applyPatch(1, snap);
      })
      .catch(() =>
        ipcClient
          .invoke<Partial<TeamsStateSnapshot>>("teams.getState")
          .then((snap) => {
            if (!cancelled && snap && typeof snap === "object") teamsStore.applyPatch(1, snap);
          })
          .catch(() => {})
      );
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    rpc.cancel(["teamName", "teamDesc", "parallel"]);
  }, [state.selectedTeamId, rpc]);

  useEffect(() => {
    rpc.cancel(["memberName", "memberAgentMd", "memberDesc"]);
  }, [state.selectedMemberId, rpc]);

  const flushTeam = () => {
    rpc.flush("teamName");
    rpc.flush("teamDesc");
    rpc.flush("parallel");
  };

  const flushMember = () => {
    rpc.flush("memberName");
    rpc.flush("memberAgentMd");
    rpc.flush("memberDesc");
  };

  const optionsForTab = (tab: string): { kind: CapabilityKind; options: CapabilityOption[] } => {
    if (tab === "skills") return { kind: "skills", options: state.skillOptions };
    if (tab === "mcp") return { kind: "mcp", options: state.mcpOptions };
    if (tab === "kb") return { kind: "kb", options: state.knowledgeOptions };
    return { kind: "tools", options: state.toolOptions };
  };

  const activeCaps = optionsForTab(state.activeCapabilityTab || "tools");
  const canEdit = state.hasSelectedTeam;

  return (
    <div className="native-page teams-page" data-testid="teams-page">
      <div className="teams-layout">
        <aside className="teams-list">
          <header className="teams-list-head">
            <div className="teams-list-title">
              <button
                type="button"
                className="native-page-back"
                onClick={() => void call("teams.navigateChat")}
              >
                ← {t("back", "返回")}
              </button>
              <h1>{t("teamsTitle", "Agent Teams")}</h1>
            </div>
            <button
              type="button"
              className="native-btn native-btn-primary teams-icon-btn"
              title={t("teamsNew", "新建")}
              onClick={() => void call("teams.create")}
            >
              ＋
            </button>
          </header>
          <div className="teams-list-items">
            {state.teams.length === 0 ? (
              <p className="teams-list-empty">{t("teamsEmpty", "还没有 Team")}</p>
            ) : (
              state.teams.map((team) => (
                <button
                  key={team.id}
                  type="button"
                  className={
                    team.id === state.selectedTeamId || team.isSelected
                      ? "teams-list-item is-selected"
                      : "teams-list-item"
                  }
                  onClick={() => {
                    flushTeam();
                    void call("teams.select", { teamId: team.id });
                  }}
                >
                  <span className="teams-list-name">{team.name || t("teamsUnnamed", "(未命名 Team)")}</span>
                  {team.meta ? <span className="teams-list-meta">{team.meta}</span> : null}
                </button>
              ))
            )}
          </div>
        </aside>

        <section className="teams-main">
          <header className="teams-topbar">
            <div className="teams-crumb">
              <span>{t("teamsTitle", "Agent Teams")}</span>
              <span className="teams-crumb-sep">/</span>
              <strong>{teamName.value || t("teamsUnnamed", "(未命名 Team)")}</strong>
              <span className={state.teamsEnabled ? "teams-badge is-on" : "teams-badge is-off"}>
                {state.enabledBadgeText || (state.teamsEnabled ? t("teamsEnabled", "已启用") : t("teamsDisabled", "未启用"))}
              </span>
              <label className="native-check teams-enable">
                <input
                  type="checkbox"
                  checked={state.teamsEnabled}
                  onChange={(event) => {
                    const enabled = event.target.checked;
                    teamsStore.setEnabledLocal(enabled);
                    void call("teams.setEnabled", { enabled });
                  }}
                />
                {t("teamsEnable", "启用")}
              </label>
            </div>
            <div className="teams-actions">
              <button
                type="button"
                className="native-btn"
                title={t("teamsImportTip", "从 .team.json 导入 Team（含 Leader / Worker Profiles）")}
                onClick={() => void call("teams.import", undefined, DIALOG_TIMEOUT_MS)}
              >
                {t("teamsImport", "导入")}
              </button>
              <button
                type="button"
                className="native-btn"
                disabled={!canEdit}
                title={t("teamsExportTip", "导出当前 Team 为可编辑的结构化 JSON")}
                onClick={() => {
                  flushTeam();
                  flushMember();
                  void call("teams.export", undefined, DIALOG_TIMEOUT_MS);
                }}
              >
                {t("teamsExport", "导出")}
              </button>
              <button type="button" className="native-btn" onClick={() => void call("teams.openTrace", undefined, DIALOG_TIMEOUT_MS)}>
                {t("teamsOpenTrace", "打开 Trace")}
              </button>
              <button type="button" className="native-btn" onClick={() => void call("teams.createSample")}>
                {t("teamsCreateSample", "创建示例")}
              </button>
              <button
                type="button"
                className="native-btn native-btn-danger"
                disabled={!canEdit}
                onClick={() => void call("teams.delete", undefined, DIALOG_TIMEOUT_MS)}
              >
                {t("teamsDelete", "删除")}
              </button>
              <button
                type="button"
                className="native-btn native-btn-primary"
                onClick={() => {
                  flushTeam();
                  flushMember();
                  void call("teams.save");
                }}
              >
                {t("teamsSave", "保存")}
              </button>
            </div>
          </header>

          <div className="teams-scroll">
            <div className="teams-editor">
              <section className="teams-card">
                <header className="teams-card-head">
                  <h2>{t("teamsBasics", "Team 基本信息")}</h2>
                  <span className="teams-badge is-config">{t("teamsConfig", "配置")}</span>
                </header>
                <div className="teams-card-body">
                  <p className="teams-hint">
                    {t(
                      "teamsBasicsHint",
                      "一期采用 Leader + Workers：这里配置成员职责与能力边界；运行时由 Leader 拆任务分派。右侧可预览组织结构，Trace 为独立弹窗。"
                    )}
                  </p>
                  <div className="teams-field-grid">
                    <label className="native-field">
                      <span>{t("teamsName", "Team 名称")}</span>
                      <input
                        value={teamName.value}
                        disabled={!canEdit}
                        onFocus={teamName.onFocus}
                        onBlur={() => {
                          teamName.onBlur();
                          rpc.flush("teamName");
                        }}
                        onChange={(event) => {
                          const name = event.target.value;
                          teamName.setValue(name);
                          rpc.schedule("teamName", () => {
                            void call("teams.patchTeam", { name });
                          });
                        }}
                      />
                    </label>
                    <label className="native-field">
                      <span>{t("teamsParallel", "最大并行 Worker")}</span>
                      <input
                        inputMode="numeric"
                        value={parallel.value}
                        disabled={!canEdit}
                        onFocus={parallel.onFocus}
                        onBlur={() => {
                          parallel.onBlur();
                          rpc.flush("parallel");
                        }}
                        onChange={(event) => {
                          const raw = event.target.value;
                          parallel.setValue(raw);
                          const parsed = Number.parseInt(raw, 10);
                          if (!Number.isFinite(parsed)) return;
                          rpc.schedule("parallel", () => {
                            void call("teams.patchTeam", { maxParallelWorkers: parsed });
                          });
                        }}
                      />
                    </label>
                  </div>
                  <label className="native-field">
                    <span>{t("teamsDescription", "描述")}</span>
                    <textarea
                      rows={3}
                      value={teamDesc.value}
                      disabled={!canEdit}
                      onFocus={teamDesc.onFocus}
                      onBlur={() => {
                        teamDesc.onBlur();
                        rpc.flush("teamDesc");
                      }}
                      onChange={(event) => {
                        const description = event.target.value;
                        teamDesc.setValue(description);
                        rpc.schedule("teamDesc", () => {
                          void call("teams.patchTeam", { description });
                        });
                      }}
                    />
                  </label>

                  <div className="teams-members-head">
                    <h3>{t("teamsMembers", "成员")}</h3>
                    <div className="teams-members-actions">
                      {state.canDeleteSelectedWorker ? (
                        <button
                          type="button"
                          className="native-btn native-btn-danger"
                          onClick={() => {
                            flushMember();
                            void call(
                              "teams.deleteWorker",
                              { memberId: state.selectedMemberId },
                              DIALOG_TIMEOUT_MS
                            );
                          }}
                        >
                          {t("teamsDeleteWorker", "删除 Worker")}
                        </button>
                      ) : null}
                      <button
                        type="button"
                        className="native-btn"
                        disabled={!canEdit}
                        onClick={() => {
                          flushMember();
                          void call("teams.addWorker");
                        }}
                      >
                        {t("teamsAddWorker", "＋ 添加 Worker")}
                      </button>
                    </div>
                  </div>

                  <div className="teams-members">
                    {state.members.map((member) => (
                      <MemberCard
                        key={member.id}
                        member={member}
                        selected={member.id === state.selectedMemberId || !!member.isSelected}
                        onSelect={() => {
                          flushMember();
                          void call("teams.selectMember", { memberId: member.id });
                        }}
                        onDelete={() => {
                          flushMember();
                          void call("teams.deleteWorker", { memberId: member.id }, DIALOG_TIMEOUT_MS);
                        }}
                      />
                    ))}
                  </div>

                  {state.statusMessage ? <p className="teams-status">{state.statusMessage}</p> : null}
                  {state.isBusy ? <p className="teams-status">{t("teamsBusy", "Team 任务运行中…")}</p> : null}
                </div>
              </section>

              {canEdit ? (
                <aside className="teams-card teams-profile">
                  <header className="teams-card-head">
                    <h2>
                      {t("teamsMemberCaps", "成员能力")} · {memberName.value || "—"}
                    </h2>
                    <span className={state.selectedMemberIsLeader ? "teams-badge is-leader" : "teams-badge is-worker"}>
                      {state.selectedMemberRole || (state.selectedMemberIsLeader ? "Leader" : "Worker")}
                    </span>
                  </header>
                  <div className="teams-card-body">
                    <label className="native-field">
                      <span>{t("teamsDisplayName", "显示名称")}</span>
                      <input
                        value={memberName.value}
                        onFocus={memberName.onFocus}
                        onBlur={() => {
                          memberName.onBlur();
                          rpc.flush("memberName");
                        }}
                        onChange={(event) => {
                          const name = event.target.value;
                          memberName.setValue(name);
                          rpc.schedule("memberName", () => {
                            void call("teams.patchMember", { name });
                          });
                        }}
                      />
                    </label>
                    <label className="native-field">
                      <span>{t("teamsAgentMd", "职责（写入 AGENT.md）")}</span>
                      <textarea
                        rows={4}
                        value={memberAgentMd.value}
                        onFocus={memberAgentMd.onFocus}
                        onBlur={() => {
                          memberAgentMd.onBlur();
                          rpc.flush("memberAgentMd");
                        }}
                        onChange={(event) => {
                          const agentMd = event.target.value;
                          memberAgentMd.setValue(agentMd);
                          rpc.schedule("memberAgentMd", () => {
                            void call("teams.patchMember", { agentMd });
                          });
                        }}
                      />
                    </label>
                    <label className="native-field">
                      <span>{t("teamsMemberSubtitle", "一句话职责（卡片副标题）")}</span>
                      <input
                        value={memberDesc.value}
                        onFocus={memberDesc.onFocus}
                        onBlur={() => {
                          memberDesc.onBlur();
                          rpc.flush("memberDesc");
                        }}
                        onChange={(event) => {
                          const description = event.target.value;
                          memberDesc.setValue(description);
                          rpc.schedule("memberDesc", () => {
                            void call("teams.patchMember", { description });
                          });
                        }}
                      />
                    </label>

                    {state.isWorkerCapabilitiesEditable ? (
                      <p className="teams-hint">
                        {t(
                          "teamsWorkerHint",
                          "Worker 配置职责与执行能力即可；team_progress / team_memory 固定附带；勾选 Skills / 知识库时分别自动附带 load_skill_through_path / knowledge_search，均无需在工具列表勾选。知识库只列出真实知识空间。不设重派次数：检查不通过时由 Leader 再 dispatch / redispatch 或新建子任务。"
                        )}
                      </p>
                    ) : null}
                    {state.isLeaderCapabilitiesLocked ? (
                      <p className="teams-hint">
                        {t(
                          "teamsLeaderHint",
                          "Leader 使用固定 team 编排工具（list / create / dispatch / collect / submit / ask_user + progress / memory），不可配置 Skills、MCP、知识库或其它执行工具。"
                        )}
                      </p>
                    ) : null}

                    {state.isWorkerCapabilitiesEditable ? (
                      <>
                        <div className="teams-tabs" role="tablist">
                          {CAP_TABS.map((tab) => (
                            <button
                              key={tab.id}
                              type="button"
                              role="tab"
                              aria-selected={activeCaps.kind === tab.id}
                              className={activeCaps.kind === tab.id ? "is-active" : undefined}
                              onClick={() => void call("teams.selectCapabilityTab", { tab: tab.id })}
                            >
                              {t(`teamsTab_${tab.id}`, tab.label)}
                            </button>
                          ))}
                        </div>
                        <CapabilityGrid kind={activeCaps.kind} options={activeCaps.options} />
                      </>
                    ) : null}

                    <h3 className="teams-org-title">{t("teamsOrgPreview", "组织预览")}</h3>
                    <div className="teams-org">
                      <div className="teams-org-node is-leader">
                        <span className="teams-badge is-leader">Leader</span>
                        <strong>{state.previewLeaderName || "Leader"}</strong>
                      </div>
                      <div className="teams-org-stem" />
                      <div className="teams-org-workers">
                        {state.previewWorkers.map((worker, index) => (
                          <div key={`${worker.name}-${index}`} className="teams-org-node is-worker">
                            <span className="teams-badge is-worker">W</span>
                            <span>{worker.name}</span>
                          </div>
                        ))}
                      </div>
                    </div>
                  </div>
                </aside>
              ) : null}
            </div>
          </div>
        </section>
      </div>
    </div>
  );
}

function MemberCard({
  member,
  selected,
  onSelect,
  onDelete,
}: {
  member: TeamMemberItem;
  selected: boolean;
  onSelect: () => void;
  onDelete: () => void;
}) {
  return (
    <div
      role="button"
      tabIndex={0}
      className={selected ? "teams-member-card is-selected" : "teams-member-card"}
      onClick={onSelect}
      onKeyDown={(event) => {
        if (event.key === "Enter" || event.key === " ") {
          event.preventDefault();
          onSelect();
        }
      }}
    >
      <div className="teams-member-top">
        <div className="teams-member-id">
          <span className={member.isLeader ? "teams-avatar is-leader" : "teams-avatar is-worker"}>
            {member.initials || "AG"}
          </span>
          <span>
            <strong>{member.displayName}</strong>
            {member.subtitle ? <em>{member.subtitle}</em> : null}
          </span>
        </div>
        <div className="teams-member-side">
          {member.isLeader ? null : (
            <button
              type="button"
              className="teams-link-danger"
              onClick={(event) => {
                event.stopPropagation();
                onDelete();
              }}
            >
              {t("teamsDeleteShort", "删除")}
            </button>
          )}
          <span className={member.isLeader ? "teams-badge is-leader" : "teams-badge is-worker"}>
            {member.roleLabel || (member.isLeader ? "Leader" : "Worker")}
          </span>
        </div>
      </div>
      {member.caps && member.caps.length > 0 ? (
        <div className="teams-chips">
          {member.caps.map((cap) => (
            <span key={cap.text} className={cap.isOn ? "teams-chip is-on" : "teams-chip"}>
              {cap.text}
            </span>
          ))}
        </div>
      ) : null}
    </div>
  );
}

function CapabilityGrid({ kind, options }: { kind: CapabilityKind; options: CapabilityOption[] }) {
  if (!options.length) {
    return <p className="teams-empty-caps">{t("teamsNoCapabilities", "暂无可选项")}</p>;
  }

  return (
    <div className="teams-caps-grid">
      {options.map((option) => {
        const enabled = option.isEnabled !== false;
        return (
          <label key={option.id} className={enabled ? "teams-check" : "teams-check is-disabled"}>
            <input
              type="checkbox"
              checked={!!option.isChecked}
              disabled={!enabled}
              onChange={(event) => {
                const checked = event.target.checked;
                if (!enabled) return;
                teamsStore.setCapabilityChecked(kind, option.id, checked);
                void call("teams.setCapability", { kind, id: option.id, checked });
              }}
            />
            <span>{option.label || option.id}</span>
          </label>
        );
      })}
    </div>
  );
}

function call(method: string, params?: Record<string, unknown>, timeoutMs = 30_000) {
  return ipcClient.invoke(method, params, timeoutMs).catch(() => {});
}

function useRemoteField(remote: string) {
  const [value, setValue] = useState(remote);
  const focused = useRef(false);

  useEffect(() => {
    if (!focused.current) setValue(remote);
  }, [remote]);

  return {
    value,
    setValue,
    onFocus: () => {
      focused.current = true;
    },
    onBlur: () => {
      focused.current = false;
    },
  };
}

function useDebouncedRpc() {
  const timers = useRef(new Map<string, ReturnType<typeof setTimeout>>());
  const pending = useRef(new Map<string, () => void>());

  const cancel = useCallback((keys: string[]) => {
    for (const key of keys) {
      const timer = timers.current.get(key);
      if (timer) clearTimeout(timer);
      timers.current.delete(key);
      pending.current.delete(key);
    }
  }, []);

  const flush = useCallback((key: string) => {
    const timer = timers.current.get(key);
    if (timer) clearTimeout(timer);
    timers.current.delete(key);
    const run = pending.current.get(key);
    pending.current.delete(key);
    run?.();
  }, []);

  const schedule = useCallback((key: string, run: () => void, ms = 200) => {
    const existing = timers.current.get(key);
    if (existing) clearTimeout(existing);
    pending.current.set(key, run);
    timers.current.set(
      key,
      setTimeout(() => {
        timers.current.delete(key);
        pending.current.delete(key);
        run();
      }, ms)
    );
  }, []);

  const flushAll = useCallback(() => {
    for (const key of [...pending.current.keys()]) flush(key);
  }, [flush]);

  useEffect(() => () => flushAll(), [flushAll]);

  return useMemo(() => ({ schedule, flush, cancel }), [schedule, flush, cancel]);
}
