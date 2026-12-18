# ADR 0002 · 把 F4 拆成 R2a（纯解析，已落地）与 R2b（触盘 IO，本轮阻塞）

- **状态**：部分采纳 — **R2a 已采纳**（静态验证，未编译）；**R2b 已阻塞 🔒**
- **代号**：R2a `TeamTaskReplayScan` / R2b `WorkspaceDiffBackfill`
- **关联**：[`../refactor/round-01-plan.md`](../refactor/round-01-plan.md) §4–§6、§13（执行结果）、§16（路线图）

## 背景

`ViewModels/MainShellViewModel.Chrome.cs` 的 Review 文件路径有一条 140 行左右的编排方法链：

1. `OnReviewFilesRequested` —— VM 编排（取文件 → 补 diff → 推 UI → 开侧栏），**必须留 VM**；
2. `TryCollectTeamFilesForReview` —— 从 `FILES_CHANGED` 卡片锚点解析 + 收集其后的 Team task id + 合并文件列表。
   这里**纯解析**与**会话状态访问**混在一起；
3. `FillMissingWriteDiffsFromWorkspace` —— 逐文件从工作区读文本补 diff，内部两个**空 catch**
   （`IOException` / `UnauthorizedAccessException`）。

原计划（F4）把整块搬进 `Services/ReviewFilesPresenter`。评审时否决，改为**按失败模式拆两段**。

## 选择

| 段 | 内容 | 落地 | 验收通道 |
|----|------|------|----------|
| **R2a** | 3 个**纯函数**抽到 `Services/TeamTaskReplayScan.cs`（`internal static`）：`ResolveAnchor` / `IndexOfAnchor` / `CollectTaskIdsAfter` | ✅ 已落地 | M2 静态门槛足够（已通过） |
| **R2b** | 触盘 IO 抽到 `Services/WorkspaceDiffBackfill.cs` | 🔒 **未执行**（文件不存在） | **只能** M1（需 .NET 10 SDK） |

R2a 的边界是硬的：新类型内**不得**出现 `System.IO` / `System.Windows` / 会话字段 / `async`，全部输入走参数。
VM 侧保留编排、`_session.Id` 守卫、`MergeByPath`、`RememberPublishedTurnFiles` 与 `TeamChatArtifacts` 调用。

## 被否方案

| 方案 | 否决理由 |
|------|----------|
| 整体抽出 `Services/ReviewFilesPresenter` | 会连带 `_activeUi`（`SessionTurnUiController`）与工作区上下文，变成多依赖构造，改动面失控；而 `OnReviewFilesRequested` 本质是 VM 编排，不该搬家 |
| 只做 R2b（一次性搬 IO） | 失败模式最难的一种先动，且必须 M1；而 R2a 是零风险的纯函数前置，先做能立刻缩小方法体 |
| 无 SDK 时「R2b 代码先写进分支、不合并」 | 会在仓库里囤积**从未编译过**的代码，并诱导后续 agent 误判「已完成」；本轮明确拒绝 |
| 用 `catch (Exception)` 合并两个空 catch 顺便简化 | 改变异常可见性：`Path.GetFullPath` 之后本不该被吞的异常类型会被吞掉。语义不属于「抽取」 |
| 加日志/诊断到 R2b | 改变输出行为（日志文件内容），属配方外改动 |

## R2b 为什么被阻塞（而不是「懒得做」）

- **唯一可观察行为不可静态判定**：R2b 成功与否，表现为「Review 面板里有没有 diff」。
  文件不存在 / 权限不足 / 被锁 → 原实现静默退化，没有异常、没有日志。
  静态门槛（grep / diff）**无法**证明这条路径行为未变。
- **改变错误可见性**：搬动会重新安排两个空 catch 的位置与作用域，这属于可观察语义。
- **决策约束**：`decision_static_mode` 第 6 条把「File IO + 静默吞异常路径」排除在本轮之外，
  要求先有测试护网再动。

解除阻塞的条件（缺一不可）：

1. 有 .NET 10 SDK（本机或 CI 可跑）；
2. **先**在未重构代码上写 `tests/Athlon.Agent.Tests/WorkspaceDiffBackfillTests.cs`（配方 §6.4 的 7 条用例）
   并跑绿 —— 护栏必须先证明自己会响；
3. 再搬动，通过配方 §6.5 的 B1–B6 + `dotnet build` 无新增警告。

## 边界与禁改点（R2a）

- 前缀剥离用 `StringComparison.Ordinal`（**大小写敏感**）；去重集合用 `StringComparer.OrdinalIgnoreCase`
  （**大小写不敏感**）——两个比较语义不同，是既有行为，不要「统一」。
- 锚点查找**首个命中即 break**；未命中以 `-1` 表达（不是抛异常、不是返回 null 索引）。
- 停止条件是 `message.Role is MessageRole.User or MessageRole.Compaction`，且必须在解析内容**之前**判断。
- 空白内容跳过 + `||` 短路顺序（空白 → `TryParse` → `seen.Add`）不得重排：`seen.Add` 有副作用。
- 结果按**出现顺序**返回；调用方按同序 `AddRange`，合并顺序才能不变。
- R2a **只减不加**：不要顺手把 `_session` 访问、`MergeByPath`、`RememberPublishedTurnFiles` 也搬进来。

## 依据（R2a 静态等价，未编译）

| 断言 | 结果 |
|------|------|
| 新文件含 `System.IO` / `System.Windows` / `_activeUi` / `_session` = 0 | 通过 |
| 新文件含 `async` / `await` / `try` / `catch` / `Task` = 0 | 通过 |
| `MessageRole.User or MessageRole.Compaction` 保留在解析之前；新文件去重仍为 `OrdinalIgnoreCase` | 通过 |
| `RememberPublishedTurnFiles` 计数不变，调用点仍在 VM | 通过 |
| `TryParseTeamTaskIdFromContent` / `TryCollectTaskFilesForReplay` 命中集合仅发生「Chrome → 新类」一处指定搬动 | 通过 |
| `MainShellViewModel.Chrome.cs` 全部 hunk 落在 `TryCollectTeamFilesForReview` 一个方法体内 | 通过 |
| 新文件 69 行（门槛 ≤ 120 / 单文件 ≤ 400） | 通过 |

**唯一非字面搬移**（已知情接受）：原实现把 store 读取交织在扫描循环内，现改为「先扫完再按序读取」。
`TryCollectTaskFilesForReplay` 只读 store、全 catch 返回空、不读 messages ⇒ 结果集与顺序一致。
次要项：`_session.Messages` 由「每迭代重读」改为「每调用一次快照」，该方法只在 UI 线程调用、
`_session` 仅在会话切换时替换 ⇒ 无可观察差异。

**未覆盖**：`TeamTaskReplayScan` 三个纯函数与 `TryCollectTeamFilesForReview`（private）**当前零测试**；
`dotnet build` / `dotnet test` 均未执行。补跑见配方 §14。

## 回滚方式

无持久化副作用（只影响内存中的列表与 diff 文本）：

```powershell
git checkout -- src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs
del src\Athlon.Agent.App\Services\TeamTaskReplayScan.cs
```

R2b 未执行 ⇒ **无需回滚**（`Services/WorkspaceDiffBackfill.cs` 从未创建）。

回滚后按配方 §5.4 的 A1–A6 重跑静态门槛，确认 `TeamTaskReplayScan` 归零、Chrome 方法体恢复原状。
