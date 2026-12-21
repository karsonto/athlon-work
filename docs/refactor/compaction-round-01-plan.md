# Compaction Round-01：参考 deepseek-harness 重写压缩算法

> 面向接手 `src/Athlon.Agent.Core/Compaction` 与 `src/Athlon.Agent.Infrastructure/ConversationCompactor.cs` 的 agent / 维护者。
> 这是**配方手册**，不是计划书：每条配方给出落点、分步变换、等价检查点、静态门槛、回滚。
> 语言约定与 `docs/refactor/round-01-plan.md` 一致：中文叙述；代码符号、路径、命令保持原文。

**本轮对象**：`ConversationCompactor`（本体 659 行 + `.Summary.cs` partial）、`PreCompletionPipeline`、`CheckpointHistoryBuilder`、`ContextCompactionSettings`。

**参照对象**：`D:\PROJECT\deepseek-harness\packages\compaction\compaction-basic`（算法参照，不在本仓库内）。

---

> ## ⚠️ 执行状态（先读这一块）
>
> | 阶段 | 内容 | 状态 | 可机器验证性 |
> |------|------|------|--------------|
> | 阶段一 | 抽取纯函数选区 | ⛔ 未开始 | ✅ 可静态 + 单测 |
> | 阶段二 | 摘要硬收敛 | ⛔ 未开始 | ✅ 可静态 + 单测 |
> | 阶段三 | 重测 + 重试收敛 | ⛔ 未开始 | ✅ 可静态 + 单测 |
> | 阶段四 | 剪枝后强制重测 | ⛔ 未开始 | ✅ 可静态 + 单测 |
> | 阶段五 | 阈值双下限对齐 | ⛔ 未开始 | ✅ 可静态 + 单测 |
> | 阶段六 | 日志式 surface replace | 🔒 **需单独确认** | ❌ 架构级，跨 round |
>
> **构建环境（与 round-01-plan.md 的记载不一致，以实测为准）**：本轮会话已成功执行
> `dotnet build src/Athlon.Agent.Core/Athlon.Agent.Core.csproj` 与 `...Infrastructure.csproj`，均 **0 error**。
> 但 `tests/Athlon.Agent.Tests` 因 `Athlon.Agent.App.exe` 运行中锁住 WPF `obj`/`bin` 而**无法本地编译**。
> 因此：**库层可编译验证，测试层只能 CI 验证**。禁止声称「测试通过」。

---

## 0. 为什么改造（问题陈述）

当前 Athlon 压缩算法有四个已被代码证实的能力缺口，均可在 `deepseek-harness` 找到对应解法：

| # | 缺口 | Athlon 现状（源码事实） | deepseek-harness 解法 | 后果 |
|---|------|------------------------|----------------------|------|
| 1 | **摘要可能不收敛** | `ConversationCompactor.cs` 生成摘要后不做大小校验 | `summarizeCompaction` 中 `framedSummaryTokenCount >= shadowedRouteTokenCount` → **抛错** | 白跑一次昂贵 LLM 调用，压缩无效 |
| 2 | **单次尝试，无收敛循环** | 只压一次；失败靠 `MiddleCutOnRetrySkipped` 特例 | `for attempt <= compactionRetries` 循环，每次**重测** | 压完仍超阈值时无补救 |
| 3 | **剪枝判定用布尔量** | `PreCompletionPipeline.ApplyTruncateArgsIfNeeded` 用 `pruneDroppedBelowTarget` 跨阈值布尔 | 剪枝后**必重测**，用实测值决策 | 判定间接，易与实际压力脱节 |
| 4 | **阈值单口径** | `TotalUtilization = (FixedOverhead + EstimatedHistory) / UsablePromptWindow` | `thresholdTokens = min(window*ratio, window - reserved - headroom)` **双下限** | 未显式保证「压完还能写输出」 |

**第 5 项（架构级）**：Athlon 用 `session.WithMessages(compactMessages)` **破坏性覆写**历史；deepseek-harness 用
`surfaceOp: { op: 'replace', startSeq, endSeq }` 在日志上做**可回放替换**，原文永存。此项见阶段六。

---

## 1. 参照算法的关键不变量

改造时**必须保住**的 deepseek-harness 不变量，逐条对应到 Athlon 落点：

| 不变量 | deepseek-harness 出处 | Athlon 落点 |
|--------|----------------------|-------------|
| **INV-1** 摘要是纯文本，故启发式价 == 路由价，可直接与区间价比较 | `region.ts` 注释 | `EstimateCompactedTokens` 已是纯文本估算 |
| **INV-2** 摘要严格小于被替换区间，否则失败 | `summarizeCompaction` | 阶段二新增 |
| **INV-3** 每次压缩后必须重测，不得复用旧测量 | `compactPressure` 循环内 `meter.measure` | 阶段三新增 |
| **INV-4** 选区不得切裂 tool_call/result 配对 | `selectCompactableRange` 回退循环 | `CheckpointHistoryBuilder` 已满足 |
| **INV-5** 保留区预算必须 < 阈值，否则配置非法 | `retainTokens >= thresholdTokens` 抛错 | 阶段五新增 |
| **INV-6** system 头永不被压缩 | `systemHead()` 保护 node 0 | Athlon 中 system 不在 `messages`，天然满足 |
| **INV-7** 压缩期间 surface 变化则放弃本次摘要 | `assertStable` | 阶段六才需要 |

> **INV-6 说明**：Athlon 的 `AgentSession.Messages` **不包含** system/runtime context
> （见 `docs/features/context-compaction.md`：「System / runtime context are **not** stored in session messages」）。
> 因此这一条 Athlon 已天然满足，改造时**不要**引入 system 消息到 messages。

---

## 2. 验收模式与标记约定

| 模式 | 定义 | 本轮可用性 |
|------|------|-----------|
| **M1** 命令级验收 | `dotnet build` + `dotnet test --filter` | 库层 ✅；测试层 ❌（App 锁定） |
| **M2** 静态等价门槛 | `grep` / `diff` / 引用计数 | ✅ |

**M1 命令矩阵（库层，本轮可跑）**

```powershell
dotnet build src/Athlon.Agent.Core/Athlon.Agent.Core.csproj -v q --nologo
dotnet build src/Athlon.Agent.Infrastructure/Athlon.Agent.Infrastructure.csproj -v q --nologo
```

**测试层（需 CI 或关闭 App）**

```powershell
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj --filter "FullyQualifiedName~Compaction"
```

> ⚠️ 若 `Athlon.Agent.App.exe` 正在运行，测试项目会因 WPF `obj`/`bin` 被锁而**编译失败**，
> 报 `MSB3027/MSB3021`（文件锁定）或 `CS2001`（`.g.cs` 缺失）。
> **这不是代码错误**，不要据此改动源码。实测记录见本文件 §7。

---

## 3. 阶段一：抽取纯函数选区

**目标**：让「选哪一段压缩」成为可独立测试的纯函数，为阶段六铺路。

**现状**：选区逻辑散在 `ConversationCompactor.SplitByRetainBudgets` /
`SplitByLegacyKeepMessages`，依赖实例状态（`settings`、`request.Plan`）。

**落点**：`src/Athlon.Agent.Core/Compaction/` 新增 `CompactRangeSelector.cs`。

**分步变换**：

1. 新建 `public static class CompactRangeSelector`，暴露纯函数：
   ```csharp
   public static CompactRange? Select(
       IReadOnlyList<ChatMessage> conversation,
       int retainTailTokenBudget,
       int maxRetainedUserMessages,
       RequestHistoryHygieneSettings? hygiene);
   ```
2. 内部**只调用** `CheckpointHistoryBuilder.TrySplit`，不复制其配对逻辑。
3. `ConversationCompactor.SplitByRetainBudgets` 改为委托给新类（保持行为等价）。

**等价检查点（M2）**：
- `grep -n "TrySplit" src/Athlon.Agent.Infrastructure/ConversationCompactor.cs` 应只剩 1 处（委托点）
- `CheckpointHistoryBuilder.cs` 内容**不变**（本轮不动它）

**禁止**：不要在此阶段修改 `ContextPressureEvaluator` 或任何阈值逻辑。

---

## 4. 阶段二：摘要硬收敛（#1）

**目标**：摘要不必被替换区间小 → **硬失败**，而非默默接受。

**现状**：`ConversationCompactor.cs` 在 `SummarizeWithRetryAsync` 成功后直接组装
`SummaryMessageBuilder.CreateSummaryPlaceholder`，**无大小校验**。

**分步变换**：

1. 在 `SummarizeWithRetryAsync` 返回后、组装 `compactMessages` 前插入校验：
   ```csharp
   var summaryMessage = SummaryMessageBuilder.CreateSummaryPlaceholder(
       summary, transcriptPath, handoffAttached: ...);
   var afterTokens = EstimateCompactedTokens(summaryMessage, retainedTail, cfg, handoffMessage);
   var prefixTokens = ContextTokenEstimator.Estimate(
       prefix, cfg.IncludeReasoningInModelContext, hygiene: cfg.RequestHistoryHygiene);
   if (afterTokens >= prefixTokens) { /* 见下 */ }
   ```
2. **失败语义必须与现状兼容**：现有 `ConversationCompactResult(session, false)` 是「未压缩」，
   直接复用该返回，并写 `CompactionDecisionLog`：
   ```
   outcome: "skipped", reason: "summary_not_smaller"
   ```
3. `_summaryFailures` 退避表**记录失败**（`RecordSummaryFailure`），避免每轮重试同一个坏摘要。

> **与 deepseek-harness 的差异（刻意保留）**：对方抛异常中止事务；Athlon 返回
> `Compacted=false`。原因：Athlon 的压缩是 `OnBeforeModelRoundAsync` 的**前置步骤**，
> 抛异常会中断整个 turn。**这是有意的适配，不是遗漏。**

**等价检查点（M2）**：
- 新增 reason 字面量 `summary_not_smaller` 仅在 `ConversationCompactor.cs` 出现 1 次
- `CompactionDecisionLog.Write` 的 `outcome` 取值集合新增 `"skipped"` 用法（已有）

**Risks**：`prefixTokens` 用未压缩估算，可能与 `afterTokens` 口径不同（后者含 hygiene）。
→ 校验**必须**两边都走 `ContextTokenEstimator.Estimate` 且传相同 `hygiene` 参数，否则误判。

---

## 5. 阶段三：重测 + 重试收敛（#2）

**目标**：压一次不够就再压，最多 `CompactionRetryLimit` 次，每次**重测**。

**现状**：`PreCompletionPipeline.RunAsync` 调用一次 `conversationCompactor.CompactIfNeededAsync`
就返回。

**落点**：`src/Athlon.Agent.Infrastructure/PreCompletionPipeline.cs`。

**分步变换**：

1. `ContextCompactionSettings` 新增：`public int CompactionRetryLimit { get; set; } = 1;`
2. `RunAsync` 中把单次调用包进循环：
   ```csharp
   for (var attempt = 0; attempt <= settings.ContextCompaction.CompactionRetryLimit; attempt++)
   {
       var result = await conversationCompactor.CompactIfNeededAsync(...);
       if (!result.Compacted) break;
       session = result.Session;
       // 重测：INV-3
       var remeasured = ContextBudgetCalculator.RecomputeHistory(budget, session.Messages, cfg, multiplier);
       if (remeasured.TotalUtilization < target) break;
   }
   ```
3. **必须**每次重测（`RecomputeHistory`），不得复用上一轮 `budget`。

**等价检查点（M2）**：
- `grep -c "CompactIfNeededAsync" PreCompletionPipeline.cs` == 1（唯一调用点在循环内）
- `CompactionRetryLimit` 默认 1，与 deepseek-harness `compactionRetries` 默认一致

**禁止**：不要在此阶段引入 panic/middle-cut 新分支。（后续的“清理旧代码”轮次已把
middle-cut 整体删除，见 §12。）

---

## 6. 阶段四：剪枝后强制重测（#3）

**目标**：用实测替换 `pruneDroppedBelowTarget` 布尔推断。

**现状**（`PreCompletionPipeline.cs`）：
```csharp
var pruneDroppedBelowTarget = beforeBudget is { } beforeBudget
    && beforeBudget.TotalUtilization >= targetUtilization
    && dynamicBudget.TotalUtilization < targetUtilization;
var honorForcedCompact = executionForce && !pruneDroppedBelowTarget;
```

**问题**：`dynamicBudget` 来自 `ApplyTruncateArgsIfNeeded` 的 `ref runtimeContext` 回写，
若截断未实际改变消息内容，`RecomputeHistory` 不会被调用，`dynamicBudget` 仍是旧值。

**分步变换**：

1. `ApplyTruncateArgsIfNeeded` 在 `truncate.Changed == true` 时**必定**回写重算后的 budget（现状已如此）；
2. 移除 `pruneDroppedBelowTarget` 布尔，改为直接用重算后 `budget.TotalUtilization` 与 `targetUtilization` 比较；
3. `honorForcedCompact = executionForce`（不再依赖布尔推断）。

**等价检查点（M2）**：
- `grep -n "pruneDroppedBelowTarget" src/` 返回 0 命中
- `budgetBeforePrune` 变量可随之删除（若无其他引用）

**Risks**：`beforeBudget` 为 null（首次无 runtimeContext）时的行为必须保持=不剪枝。

---

## 7. 阶段五：阈值双下限（#5）

**目标**：阈值同时受「窗口比例」与「扣除输出+headroom 后的实际可用」两个下限约束。

**现状**：`ContextBudgetCalculator.Compute` 只算
```
historyBudget = max(0, totalWindow - reservedOutput - fixedOverhead)
```
无独立 `headroomTokens` 概念。

**分步变换**：

1. `DynamicCompactionSettings` 新增 `public int HeadroomTokens { get; set; }`（默认见 §7.1）；
2. `ContextBudgetCalculator.Compute` 增加压力预算：
   ```
   pressureBudget = historyBudget - HeadroomTokens
   thresholdTokens = floor(min(totalWindow * TargetUtilization, pressureBudget))
   ```
3. **保留 `TotalUtilization` 语义不变**（UI 计量依赖它），仅新增 `ThresholdTokens` 字段供决策；
4. 配置校验：`retainTokens >= thresholdTokens` → 加载期抛错（INV-5）。

### 7.1 默认值取值说明

deepseek-harness 默认 `headroomTokens = 65536`，但那是**为 128K+ 窗口**设计的。
Athlon 默认 `ContextWindowTokens = 131072`，若直接照搬 64K 会使得
`pressureBudget` 极小（131072 - 保留输出 - fixedOverhead - 65536）。

**建议默认 `HeadroomTokens = 8192`**，并在文档中明确：**这不是对齐 deepseek-harness 的数值，
而是对齐它的「双下限」结构**。数值需实测调优。

> ⚠️ 此阶段会改变**压缩触发频率**，属于行为变更。必须先在 1 个模型配置上实测，
> 确认不会导致「每轮都压缩」。

**等价检查点（M2）**：
- `ContextBudgetSnapshot.ThresholdTokens` 为非负整数
- `TotalUtilization` 计算公式**未改**（`grep` 比对）

---

## 8. 阶段六：日志式 surface replace（#4）🔒

**目标**：压缩不再破坏性覆写历史，改为在日志上记录 replace 操作。

**这是架构级改造，禁止与阶段一~五合并在同一个 PR。**

### 8.1 为什么不能一步做完

| 受影响的层 | 具体内容 | 风险 |
|-----------|---------|------|
| `AgentSession.Messages` | 从 `IReadOnlyList<ChatMessage>` 变为日志 + surface 投影 | 全线编译错误 |
| 存储格式 | `session.json` / `conversation.jsonl` 结构与回放 | 旧会话无法加载 |
| UI 时间线 | `ChatTimelineOrder`、`WebChatView*`、`IChatTimelineSurface` | 显示错乱 |
| 会话切换 | `docs/session-switch-architecture.md` 的缓存全失效 | 性能回退 |
| 压缩自身 | `CheckpointHistoryBuilder` / `ConversationCompactor` 重写 | 行为不可预测 |

### 8.2 前置条件（全部满足才可开工）

- [ ] 阶段一~五已合并且 CI 绿
- [ ] 有**完整的压缩回归测试集**（当前 `ContextMemoryTests` 覆盖不足）
- [ ] 有旧 `session.json` 的兼容读取策略与回滚方案
- [ ] 单独写一份 `docs/adr/` 记录决策

### 8.3 建议的中间态（降低风险）

不做完整 event-sourcing，只引入**最小可回放语义**：

1. 压缩时**同时**写入：
   - 现有 `session.WithMessages(...)`（保持兼容）
   - 新增 `compaction/record` 事件，记录 `{ shadowedMessageIds, summaryMessageId, tokensBefore, tokensAfter }`
2. 该事件仅用于**审计与回滚**，不参与 surface 计算；
3. 待验证稳定后，再考虑让 `Messages` 从日志派生。

**这一步不需要改存储格式，只是新增一个旁路事件流**，风险可控。

---

## 9. 每阶段的回滚

```powershell
# 单文件回滚（示例：阶段二）
git checkout -- src/Athlon.Agent.Infrastructure/ConversationCompactor.cs

# 单阶段回滚（若已提交）
git revert <commit>

# handoff 修复的暂存（本轮开工前已 stash）
git stash list                      # 查看
git stash pop                       # 恢复
```

---

## 10. 与 handoff 修复的关系

本轮开工前已将 handoff 修复（`SessionHandoffFreshness` 等 10 个文件）**stash 暂存**：

```
stash@{0}: On main: handoff-freshness (unverified, parked before compaction rewrite)
```

**该 stash 未验证、未编译、未跑测试。** 若后续要恢复：

1. `git stash pop`
2. 注意它会与阶段一~五的 `ConversationCompactor.cs` 改动**冲突**
3. 恢复后必须重新编译并跑 `ContextMemoryTests`

**建议**：压缩算法改造完成并稳定后，再单独评估 handoff 是否仍需要。

---

## 11. 已知不一致（改造前需知晓）

| 不一致 | 说明 |
|--------|------|
| ~~`context-compaction.md` 称 middle-cut「Removed」~~ | **已解决**：清理轮次把 `MiddleCutOnRetrySkipped` 及其 4 个配置、`ApplyMiddleCutCompactAsync`、`AgentTurnCoordinator` 分支、诊断码一并删除 |
| `round-01-plan.md` 称「本机无 .NET 工具链」 | 本轮实测 `dotnet build` 可用（Core / Infrastructure / App `-t:Compile`）；测试项目仍受 App 进程文件锁限制 |
| `PreCompletionPipeline` 中 `IsFixedOverheadDominating` 只记日志不 return | `ConversationCompactor` 中同名判断会 return，语义分裂 |

**改造时不要顺带修这些**，除非单独确认。
