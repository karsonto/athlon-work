# Surface 调用点清单（终态）

**状态（2026-12-21）**：**对齐完成（cutover）**。`events.jsonl` 唯一历史写入；`Messages` / `conversation.jsonl` 为投影与显示缓存。本机无完整 `dotnet test`，以 CI 为准。

## 写入（必须经 Commit / replace）

| 路径 | 做法 |
|------|------|
| Chat / 工具 | `PersistMessageAsync` → `CommitMessageAsync` → transcript |
| Teams / Room / Scheduler | `CommitMessageAsync` |
| 压缩 | `SurfaceReplace`（必成）+ audit/handoff；拒绝空投影覆写 |
| Clear / Delete | `CommitClear*` / `CommitDelete*`（人轨目标） |
| Fork | 先种子 events 再投影缓存 |
| Reconcile / 切会话检查点 | `CommitMessageAsync` |
| truncate-args | ephemeral only |

## 读取

| 路径 | 做法 |
|------|------|
| 出站 / 预算 / 记忆 / 手动压缩前 | `Sync` + `ResolveModelAsync` |
| Team 成员冷启动 | `SyncModelCacheAsync` |
| UI / Older | 人轨投影 |
| 无 events 旧会话 | 首次 Commit `LoadOrSynthesize` |

## 兜底

- `NullSessionEventStore` = **进程内内存日志**（非静默 no-op），供测试 / 未注入文件存储时使用
