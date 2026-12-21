# ADR 0003 · 会话事件日志 + Surface 投影（人机双轨）

- **状态**：已采纳（2026-12-21，**cutover 完成**：events 唯一历史写入；Messages / conversation.jsonl 为投影与显示缓存；关键旁路已收；**本机未跑完整 dotnet test，以 CI 为准**）
- **代号**：compaction stage-6 / event-surface
- **关联**：[`../refactor/compaction-round-01-plan.md`](../refactor/compaction-round-01-plan.md) §8；[`../features/context-compaction.md`](../features/context-compaction.md)

## 背景

DeepSeek Harness 用 append-only **event log** 与可折叠 **conversation surface**（`surfaceOp: replace`）分离「原文永存」与「模型可见历史」。Athlon 此前用 `session.WithMessages(...)` 破坏性覆写模型面，并曾短暂双写 events + Messages。

## 选择

1. `sessions/{id}/events.jsonl` 为会话历史**唯一真相源**（`SessionEvent` + `SurfaceOp`）。
2. `SurfaceProjector` 产出 **Model surface** 与 **Human track**（append-origin + Summary checkpoint）。
3. `AgentSession.Messages` 仅为模型面投影缓存，经 `SessionSurfaceAccess.Commit*` / `SyncModelCacheAsync` 回写；禁止旁路 `WithMessages` 作为第二写路径。
4. `conversation.jsonl` 仅为 UI 显示物化，由 Commit 之后的 transcript Append / ReplaceDisplay 维护。
5. 旧会话无 events 时，首次 Commit / 压缩 replace 前由 `SessionEventSynthesizer` 从 Messages 合成一次。

## 被否方案

| 方案 | 否决理由 |
|------|----------|
| 长期双写 events + 独立维护 Messages | 与 Sync/Resolve 打架，偏离 DSH |
| 只加强 `compaction.jsonl`、不引入 events | 无法成为模型历史真相源 |
| 照搬 DSH `headroomTokens=65536` | 与本 ADR 无关 |

## 边界与禁改点

- `session.json` 仍可序列化 `Messages` 字段（缓存），但写入必须来自投影。
- 禁止自动压缩路径用模型面整表抹平人轨（Clear/Delete 走事件）。
- 新逻辑放 `Athlon.Agent.Core/SessionEvents`，不堆 `MainShellViewModel`。
- System / runtime context 仍不进入 event log（INV-6）。

## 依据

- DSH：log 追加 + surface fold；压缩不删原文；无原地改写正文。

## 回滚方式

```powershell
git checkout -- docs/adr/0003-event-sourced-session-surface.md docs/features/context-compaction.md
git revert <cutover-commit>
```
