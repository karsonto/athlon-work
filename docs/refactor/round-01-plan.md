# Round-01 重构配方手册（R1 / R2a / R2b + F1/F2/F3 护网）

> 面向下一个接手 `src/Athlon.Agent.App` 上帝类周边的 agent / 维护者。
> 这是**配方（recipe）手册**，不是计划书：每条配方给出落点、分步变换、等价检查点、静态门槛、回滚。
> 语言约定：本文件与 `docs/development/*.md` 一致使用中文；代码符号、路径、命令保持原文。

**本轮对象**：`MainShellViewModel`（本体 `MainShellViewModel.cs` 1272 行 + 9 个 partial 文件，共 10 个文件）、`SessionTurnUiController`（本体 + 7 个 partial 文件）、
`TeamsPageViewModel`（1415 行）及其周边静态助手。

> ## ⚠️ 执行状态（2026-12-18 收尾，先读这一块）
>
> | 配方 | 状态 | 说明 |
> |------|------|------|
> | R1 · `ICodeBlockNoticeHost` | ✅ **已执行**，`[static-verified]` | 3 个文件改动，静态门槛 C1–C5 通过；**未编译、未跑测试** |
> | R2a · `TeamTaskReplayScan` | ✅ **已执行**，`[static-verified]` | 2 个文件改动，静态门槛 A1–A6 通过；**未编译、未跑测试** |
> | R2b · `WorkspaceDiffBackfill` | 🔒 **未执行** | 唯一可观察行为不可静态判定；需 .NET 10 SDK + 测试护网（§6.6、ADR 0002） |
> | F2 / F3 / F1 | ⛔ **未开始** | 顺序与前置见 §16 |
>
> **本轮基线仍然是 UNVERIFIED（既非绿也非红）**：本机无任何 .NET 工具链，
> 所以「已执行」= 代码已改、静态论证已过，**不等于**构建通过或测试通过。
> 补跑清单见 §14；逐文件回滚见 §13.3；决策与被否方案见 `docs/adr/`。

---

## 0. 环境现状与风险声明（先读这段）

**本轮基线 = UNVERIFIED，既不是绿也不是红。**

- 本手册的作者环境**没有任何 .NET 工具链**：`dotnet` / `msbuild` / Visual Studio / NuGet 缓存均不存在，
  全盘搜索无 `dotnet.exe`，PowerShell 被组策略封禁。证据与穷举过程记录在团队记忆
  `test_harness`（v2），不在本仓库内。
- 因此本手册**没有执行过** `dotnet build` 或 `dotnet test`。文中所有 file:line 是用 `file_read` / `grep_files`
  逐行核对过的**源码事实**，但 C# 片段本身是**未编译的**，属于“按签名照写”的配方，不是可直接粘贴的成品。
- 推论（请当真）：
  1. 任何配方落地后，都必须按 §2 跑对应门槛，或明确标注 `[static-verified]` 并在 CI 首跑后复核。
  2. 标 🔒M1 的步骤**没有**机器验证背书，**禁止**在无测试环境合并。
  3. 本轮的静态等价结论（M2）只证明“语义被搬动”，不证明“代码能编译”。

**必须重跑基线（M1）的时机**

| 时机 | 为什么 |
|------|--------|
| 第一次拿到 .NET 10 SDK（本机或 CI） | 从未编译过，第一次编译会暴露配方里的语法/可见性错误 |
| 任何 🔒M1 步骤合并前 | 该步骤的唯一验收通道就是测试 |
| 改动涉及本手册引用的任一文件 | 行号会漂移；先 `grep` 定位符号，再套配方 |
| 新增 / 调整测试之后 | 新断言必须先在被测代码未重构时跑绿（护栏有效性前提） |

**怎么重跑**：见 §2 命令矩阵。重跑顺序固定为 `restore → build(Debug) → test(单类 filter) → 全量 test`。

**行号约定**：文中所有 `file:line` 是 2026-12-18 在本仓库实测值。
**永远按符号定位，不要按行号跳转**；如果 `grep` 不到该符号，说明代码已漂移，先重读文件再决定。

---

## 1. 两种验收模式与标记约定

| 模式 | 定义 | 可用环境 | 能证明什么 |
|------|------|----------|------------|
| **M1** 命令级验收 | `dotnet build` + 指定 filter 的 `dotnet test` | 需 .NET 10 SDK | 能编译、行为未被破坏 |
| **M2** 静态等价门槛 | `grep` / `diff` / 行数 / 引用计数等可机械判定的断言 | 任何环境（含本机） | 语义被搬动、边界未被顺带修改 |

标记：

- **🔒M1** — 该步骤只能靠 M1 验收；**⚠ 禁止在无测试环境执行 / 合并**。
- **`[static-verified]`** — 无 SDK 时合并的 commit message 必带后缀，便于日后追溯“这步从未编译过”。
- 只有**同时**给出 M1 与 M2 的步骤，才允许在无测试环境合并；只给 M2 的步骤按 M2 合并并标 `[static-verified]`。

全局禁令（每条配方共用，不再重复）：

1. 不整体重写文件、不批量改名、不做配方外的清理或格式化。
2. 不新增 `catch`、不新增日志、不调整异常吞掉策略。
3. 不动 XAML、不改公开 API 与访问级别（除非配方显式要求）。
4. 不删除、不放宽既有断言；不为测试在 `src/` 加构造重载或 internal 后门。
5. 一步一 commit；回滚优先 `git revert <sha>`。

---

## 2. 验证命令矩阵

### 2.1 本机（当前环境）

| 能做的 | 不能做的 |
|--------|----------|
| 读文件、`grep` 符号、`diff` 比对、行数统计、引用计数 | `dotnet build` / `dotnet test` / `msbuild` / PowerShell 脚本 |

本机**没有任何可用编译命令**；只能执行 §9 的 M2 门槛。若机器上真的装了 SDK，
按 §2.3 的单项目命令自证，然后在提交说明里去掉 `[static-verified]`。

### 2.2 CI（原文取自 `.github/workflows/ci.yml`，勿改写）

触发：`push` 与 `pull_request`，分支 `main` / `master` / `develop`。Runner：`windows-latest`，超时 90 分钟。

```yaml
- name: Build web SPAs
  shell: pwsh
  run: ./tools/build-web.ps1

- name: Restore
  run: dotnet restore Athlon.Agent.slnx

- name: Build Debug
  run: dotnet build Athlon.Agent.slnx --configuration Debug --no-restore

- name: Build Release
  run: dotnet build Athlon.Agent.slnx --configuration Release --no-restore

- name: Test Release
  run: dotnet test Athlon.Agent.slnx --configuration Release --no-build --logger "console;verbosity=normal" --blame-hang-timeout 20m --blame-hang-dump-type mini
```

CI 环境：`actions/setup-dotnet` 的 `dotnet-version: '10.0.x'`、`actions/setup-node` 的 `node-version: '24'`。
本地 SDK 由 `global.json` 钉在 `10.0.100`（`rollForward: latestFeature`）。

### 2.3 单项目 / 单测试类命令（本手册派生，非 CI 原文；需 SDK）

```powershell
dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -c Debug
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug --filter "FullyQualifiedName~FlowDocumentCodeBlockEnhancerTests"
```

应用正在运行、输出 DLL 被占用时（命令出自 `CONTRIBUTING.md`）：

```powershell
dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -p:OutDir=.\artifacts\verify\out\
```

`Directory.Build.targets` 已把 `artifacts/**` 排除在默认编译项外，所以 `artifacts/` 下可以留验证产物。

---

## 3. R1 · IntroduceInterface（F5）：切断代码块复制提示对具体 VM 的依赖

**为什么做**：`FlowDocumentCodeBlockEnhancer` 是 `static` 服务，却用 `is ViewModels.MainShellViewModel`
对 UI 宿主做具体类型判定 —— 服务层反向依赖了 ViewModel 的具体类型。改为窄接口后依赖方向变单向。

**风险**：LOW（2 行逻辑 + 1 行声明 + 1 个新文件）。M2 足够合并。

### 3.1 落点（实测）

| 位置 | 现状 |
|------|------|
| `src/Athlon.Agent.App/Services/FlowDocumentCodeBlockEnhancer.cs:13` | `public static class FlowDocumentCodeBlockEnhancer` |
| 同文件 `:19` | `public static void Enhance(FlowDocument document, IReadOnlyList<FencedBlockInfo>? fencedBlocks)` |
| 同文件 `:437` | `private static BlockUIContainer BuildCard(string language, string codeText)` |
| 同文件 `:459` | `Clipboard.SetText(codeText);` |
| 同文件 `:460` | `if (Application.Current?.MainWindow?.DataContext is ViewModels.MainShellViewModel vm)` ← **改这行** |
| 同文件 `:462` | `vm.ShowCopyNotice(Strings.Get("FlowDoc_CopyNotice"));` ← **改这行** |
| 同文件 `:469` | `if (IsHtmlLanguage(language))`（HTML 预览分支，不动） |
| `src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs:38-47` | 类声明与 12 个接口列表（`IDisposable` + `ISessionHost` + `INavigationService` + 9 个 `Services.Chat.I*BridgeHost`）；`:47` 为 `Services.Chat.ISkillHubBridgeHost` ← **追加 1 行** |
| `src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs:1221` | `public void ShowCopyNotice(string message)` 已存在且 public（零成员改动） |
| `src/Athlon.Agent.App/MainWindow.xaml.cs:20` / `:66` | `_viewModel` 字段 / `DataContext = _viewModel;`（宿主唯一来源，**不动**） |

### 3.2 新类型（完整签名）

新建 `src/Athlon.Agent.App/Services/ICodeBlockNoticeHost.cs`：

```csharp
namespace Athlon.Agent.App.Services;

/// <summary>
/// Host surface a code-block card uses to acknowledge a copy action. Resolved from the main
/// window's DataContext, so the enhancer never depends on a concrete view model.
/// </summary>
public interface ICodeBlockNoticeHost
{
    /// <summary>Shows the "copied" notice. Contract: must not throw.</summary>
    void ShowCopyNotice(string message);
}
```

**必须是 `public`**：`MainShellViewModel` 是 public 类型，实现 internal 接口会触发 CS0061（编译器强制，与本项目是否装 SDK 无关）。

### 3.3 分步变换（每步单独可编译）

1. 新建上面的接口文件。零引用，单独编译通过。
2. `FlowDocumentCodeBlockEnhancer.cs:460` → `if (Application.Current?.MainWindow?.DataContext is ICodeBlockNoticeHost noticeHost)`。
   接口与 Enhancer 同在 `Athlon.Agent.App.Services` 命名空间，**不需要新增 `using`**。
3. 同文件 `:462` → `noticeHost.ShowCopyNotice(Strings.Get("FlowDoc_CopyNotice"));`
   文案键、抑制条件（`!string.IsNullOrEmpty(codeText)`）一字不改。
4. `MainShellViewModel.cs:47` 行尾补逗号，追加一行 `Services.ICodeBlockNoticeHost`（与相邻的 `Services.Chat.I*BridgeHost` 写法一致，
   依赖父命名空间解析，无需新增 `using`）。
5. 不动 `MainWindow.xaml.cs`、不清理 `using`、不改 `ShowCopyNotice` / `ShowShellToast`。

**明确否掉的方案**

- 不注入构造参数：Enhancer 是静态类，注入要改全部调用点（`Enhance` 的调用者遍布渲染路径）。
- 不加静态可变属性/委托：会造成跨测试污染，并要求生产端新增 wiring。
- 若要测“正向通知”，用测试侧 `Application.Current.MainWindow = new Window { DataContext = fake }`（STA），
  生产代码**不需要**为测试加接缝。

### 3.4 等价检查点（C 系列，全部 M2）

| # | 断言 | 说明 |
|---|------|------|
| C1 | 改前 `grep -rn "ICodeBlockNoticeHost" src tests` = 0；改后 = 3（接口定义 + `is` 判定 + 接口列表） | 防止顺手加实现 |
| C2 | 改后 `grep -rn "ViewModels.MainShellViewModel" src/Athlon.Agent.App/Services` = 0 | 依赖切断的判据 |
| C3 | `grep -rn "ShowCopyNotice" src` = **3**（接口声明 + VM 实现 + Enhancer 调用点），实现行内容不变 | 成员没被移动/改签名 |

> **C3 口径修正（2026-12-18 实测）**：原写「= 2（接口 + 实现）」漏算了本配方第 3 步自己要求保留的**调用点**，
> 改动前就不自洽。实测 3 处成立：`Services/ICodeBlockNoticeHost.cs:10`（声明）、
> `ViewModels/MainShellViewModel.cs:1222`（实现）、`Services/FlowDocumentCodeBlockEnhancer.cs:462`（调用）。
> 判定按意图（成员未移动、未改签名）通过。
| C4 | `FlowDocumentCodeBlockEnhancer.cs` 的 diff 只有 2 行变动，且无新增 `using` | 改动面可控 |
| C5 | 同文件 `Clipboard.SetText` 计数 = 1、`FlowDoc_CopyNotice` 计数 = 1 | 剪贴板与文案路径未变 |

### 3.5 静态门槛与回滚

- 门槛：C1–C5 全绿 + `git diff --stat` 只涉及 3 个文件（1 新增 2 修改）。
- 可选 M1：`dotnet test ... --filter "FullyQualifiedName~FlowDocumentCodeBlockEnhancerTests"`（现有 10 个 `[Fact]`，见 `tests/Athlon.Agent.Tests/FlowDocumentCodeBlockEnhancerTests.cs`）。
  注意：**正向通知路径当前无测试覆盖**（测试环境里 `Application.Current?.MainWindow` 为 null），R1 不新增该测试。
- 回滚：`git revert <sha>`；无数据/配置改动。

---

## 4. R2 为什么必须拆成 R2a / R2b

原计划把 `MainShellViewModel.Chrome.cs:406-546` 整块搬进 `Services/ReviewFilesPresenter`。**否决**，改为两段搬动。

| 维度 | R2a（纯解析） | R2b（触盘 IO） |
|------|---------------|----------------|
| 失败模式 | 纯函数错 → 列表错，可逐行比对 | 静默吞 `IOException` / `UnauthorizedAccessException`，**唯一可观察行为是 Review 面板里有没有 diff**，静态不可判 |
| 验收通道 | M2 足够 | 必须 M1（🔒） |
| 回滚粒度 | 单点 | 单点 |
| 合并策略 | 可无 SDK 合并 | 只允许“写代码不合并”，或跑完 M1 再合并 |

否决 `ReviewFilesPresenter` 的具体理由：它会连带 `_activeUi`（`SessionTurnUiController`）与 `WorkspacePane`
两个依赖，变成 4 依赖构造，改动面失控；而 `OnReviewFilesRequested`（`MainShellViewModel.Chrome.cs:406-420`）
本质是 VM 编排（取文件 → 补 diff → 推 UI → 开侧栏），不该搬家。

**路径校正**：旧交接稿把落点简写成 `Chrome.cs`，真实文件是
`src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs`（partial 类文件；R2a 搬出后 593 行，搬出前 618 行）。

---

## 5. R2a · ExtractClass（纯函数）：`TeamTaskReplayScan`

**目标**：把 “FILES_CHANGED 卡片锚点解析 + 其后 Team task id 收集” 这段**纯逻辑**从 VM 抽出。
**禁止**：新文件里出现 `System.IO`、`System.Windows`、`_session`、`_activeUi`、任何异步/IO。

### 5.1 落点（实测，`src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs`）

| 行 | 内容 |
|----|------|
| `:408` | `var files = _activeUi.GetTurnFiles(e.EntryId);`（留 VM） |
| `:412` | `files = TryCollectTeamFilesForReview(e.EntryId);`（调用点，留 VM） |
| `:423` | `private IReadOnlyList<ModifiedFileViewModel> TryCollectTeamFilesForReview(string? entryId)` |
| `:425-428` | `entryId` / `_session.Id` 空值守卫 |
| `:430-436` | `files:` 前缀剥离 + anchor 空值守卫 ← **搬进 `ResolveAnchor`** |
| `:438-446` | 线性查找 anchor 的索引（找不到为 -1） ← **搬进 `IndexOfAnchor`** |
| `:448-451` | `start < 0` 守卫（留 VM，或由 `IndexOfAnchor` 返回 -1 表达） |
| `:453-471` | `seen`（`StringComparer.OrdinalIgnoreCase`）去重 + 遇到 `MessageRole.User/Compaction` 停止 + `TryParseTeamTaskIdFromContent` ← **搬进 `CollectTaskIdsAfter`** |
| `:470` | `files.AddRange(TeamChatArtifacts.TryCollectTaskFilesForReplay(...))`（留 VM） |
| `:473-479` | `SessionModifiedFilesTracker.MergeByPath` + `_activeUi.RememberPublishedTurnFiles` + return（留 VM） |

### 5.2 新类型（签名）

`src/Athlon.Agent.App/Services/TeamTaskReplayScan.cs`，`internal static class TeamTaskReplayScan`：

```csharp
namespace Athlon.Agent.App.Services;

internal static class TeamTaskReplayScan
{
    /// <summary>Strips the "files:" card prefix; null when no usable anchor remains.</summary>
    public static string? ResolveAnchor(string? entryId);

    /// <summary>Index of the message whose Id equals <paramref name="anchor"/>; -1 when absent.</summary>
    public static int IndexOfAnchor(IReadOnlyList<ChatMessage> messages, string anchor);

    /// <summary>
    /// Team task ids referenced after <paramref name="startIndex"/>, first occurrence wins
    /// (case-insensitive), stopping at the next User or Compaction message.
    /// </summary>
    public static IReadOnlyList<string> CollectTaskIdsAfter(IReadOnlyList<ChatMessage> messages, int startIndex);
}
```

类型来源（已核实）：`ChatMessage` / `MessageRole` 在 `src/Athlon.Agent.Core/AgentDomain.cs`（命名空间 `Athlon.Agent.Core`）；
`_session` 是 `AgentSession`（`MainShellViewModel.cs:88`），`Messages` 为 `IReadOnlyList<ChatMessage>`。

### 5.3 等价硬约束（搬动时逐条对照）

1. `files:` 前缀比较用 `StringComparison.Ordinal`（大小写敏感），原样保留。
2. 锚点查找用 `StringComparison.Ordinal`，第一个命中即 `break`。
3. 去重集合必须是 `new HashSet<string>(StringComparer.OrdinalIgnoreCase)` —— **大小写不敏感**是现有行为。
4. 停止条件是 `message.Role is MessageRole.User or MessageRole.Compaction`，且在解析内容**之前**判断。
5. 跳过 `string.IsNullOrWhiteSpace(message.Content)` 的消息。
6. 结果按**出现顺序**返回；VM 按同序逐个 `AddRange`，合并顺序与原来完全一致。
7. `_session.Id` 空值守卫**留在 VM**（那是会话状态，不是纯函数输入）。

VM 改后形态（示意，保留原有缩进风格）：

```csharp
private IReadOnlyList<ModifiedFileViewModel> TryCollectTeamFilesForReview(string? entryId)
{
    if (string.IsNullOrWhiteSpace(_session.Id))
    {
        return Array.Empty<ModifiedFileViewModel>();
    }

    var anchor = TeamTaskReplayScan.ResolveAnchor(entryId);
    if (anchor is null)
    {
        return Array.Empty<ModifiedFileViewModel>();
    }

    var start = TeamTaskReplayScan.IndexOfAnchor(_session.Messages, anchor);
    if (start < 0)
    {
        return Array.Empty<ModifiedFileViewModel>();
    }

    var files = new List<ModifiedFileViewModel>();
    foreach (var taskId in TeamTaskReplayScan.CollectTaskIdsAfter(_session.Messages, start))
    {
        files.AddRange(TeamChatArtifacts.TryCollectTaskFilesForReplay(_session.Id, taskId));
    }

    var merged = SessionModifiedFilesTracker.MergeByPath(files);
    if (merged.Count > 0)
    {
        _activeUi.RememberPublishedTurnFiles(entryId, merged);
    }

    return merged;
}
```

### 5.4 等价检查点（A 系列）

| # | 断言 |
|---|------|
| A1 | 新文件内 `grep -n "System.IO\|System.Windows\|_activeUi\|_session"` = 0 命中 |
| A2 | 新文件无 `async` / `Task` / `try` / `catch`（纯函数） |
| A3 | 该角色判断在 `src` 内的命中**集合不变**；`StringComparer.OrdinalIgnoreCase` 在新文件中出现 1 次 |
| A4 | `RememberPublishedTurnFiles` 命中**数与调用点集合不变**（调用点仍在 VM） |

> **A3 / A4 口径修正（2026-12-18 实测）**：原写「A3 = 1」「A4 = 2」在**改动前**就不成立。
> 实测 A3 = 4（既有 3 处 + 新类 `TeamTaskReplayScan.cs:52`；`Chrome.cs` 原命中已消失）；
> A4 = 5（定义 `SessionTurnUiController.cs:378` + 4 个调用点，其中 `Chrome.cs:451` 是 VM 侧调用，保留）。
> 这类门槛应断言「**集合/计数不因搬动而改变**」，不要写死一个从未成立的小数字——
> 否则下一个 agent 会把「通过」误读成「原来如此」。
| A5 | `grep -rn "TryParseTeamTaskIdFromContent\|TryCollectTaskFilesForReplay" src` 命中集合不变（仍是 `TeamChatArtifacts.cs` 定义 + VM/新类调用） |
| A6 | `git diff` 只触及 2 个文件：新增 `TeamTaskReplayScan.cs` + `MainShellViewModel.Chrome.cs` 的该方法；同文件其它方法零改动 |

### 5.5 门槛与回滚

- 门槛：A1–A6 + 新文件 ≤ 120 行。**可无 SDK 合并**，commit 标 `[static-verified]`。
- 可选 M1（若已有测试工厂）：暂无可直接覆盖的既有测试类，`TryCollectTeamFilesForReview` 是 private，
  建议下一轮用 `InternalsVisibleTo`（已存在，见 `src/Athlon.Agent.App/Athlon.Agent.App.csproj` 的
  `<InternalsVisibleTo Include="Athlon.Agent.Tests" />`）直接测 `TeamTaskReplayScan` 的三个纯函数。
- 回滚：`git revert <sha>`；无持久化副作用。

---

## 6. R2b · ExtractClass（IO）：`WorkspaceDiffBackfill` 🔒M1

**⚠ 禁止在无测试环境执行 / 合并**：该块唯一可观察行为是 Review 面板里“有没有 diff”，静态门槛判不了。

### 6.1 落点（`src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs`）

| 行 | 内容 | 归属 |
|----|------|------|
| `:486` | `private void FillMissingWriteDiffsFromWorkspace(IReadOnlyList<ModifiedFileViewModel> files)` | 方法壳留 VM |
| `:488-491` | `if (_workspaceContext.Kind == WorkspaceKind.Ssh) return;` | **留 VM**（策略） |
| `:493-499` | `workspaceRoot = _session.ActiveWorkspace ?? _workspaceContext.RootPath` | **留 VM**（状态取值） |
| `:501-505` | `Path.GetFullPath(workspaceRoot)` + 空值返回 | 搬 |
| `:507` | `rootPrefix`（`TrimEnd(DirectorySeparatorChar) + DirectorySeparatorChar`） | 搬 |
| `:508-545` | 逐文件：跳过已 `HasDiff` / 空 `RelativePath`；越界前缀检查；`File.Exists`；读文本；生成 diff | 搬 |
| `:537` | `file.SetDiff(UnifiedDiffGenerator.Generate(string.Empty, text, file.RelativePath));` | 搬（实参顺序**不可换**） |
| `:539` / `:542` | `catch (IOException) { }` / `catch (UnauthorizedAccessException) { }` | 搬，**两个都留、顺序不变、不合并不加日志** |

### 6.2 新类型（签名）

`src/Athlon.Agent.App/Services/WorkspaceDiffBackfill.cs`，`internal static class WorkspaceDiffBackfill`：

```csharp
namespace Athlon.Agent.App.Services;

internal static class WorkspaceDiffBackfill
{
    /// <summary>
    /// Best-effort: for each file without a diff, reads it from <paramref name="workspaceRoot"/>
    /// and stores an empty→current unified diff. Access failures are swallowed on purpose.
    /// </summary>
    public static void FillFromWorkspace(
        IReadOnlyList<ModifiedFileViewModel> files,
        string? workspaceRoot);
}
```

VM 改后形态：

```csharp
private void FillMissingWriteDiffsFromWorkspace(IReadOnlyList<ModifiedFileViewModel> files)
{
    if (_workspaceContext.Kind == WorkspaceKind.Ssh)
    {
        return;
    }

    var workspaceRoot = !string.IsNullOrWhiteSpace(_session.ActiveWorkspace)
        ? _session.ActiveWorkspace
        : _workspaceContext.RootPath;
    WorkspaceDiffBackfill.FillFromWorkspace(files, workspaceRoot);
}
```

### 6.3 为什么两个空 catch 必须原样保留

- 这是**有意的 best-effort**：Review 面板的 diff 是显示增强，读文件失败（权限、锁、被删）不该冒泡到 UI 线程，
  更不该弹 toast。原代码就是这么写的，抽取**不重写语义**。
- 顺序不可合并：先 `IOException` 后 `UnauthorizedAccessException`；合并成 `catch (Exception)` 会吞掉
  `Path.GetFullPath` 之后本不该被吞的异常类型。
- 不加日志：会改变输出行为（`App.StartupTrace` / 日志文件内容），属于配方外改动。

### 6.4 配套测试规格（M1，必须与代码同批）

新建 `tests/Athlon.Agent.Tests/WorkspaceDiffBackfillTests.cs`（`InternalsVisibleTo` 已具备，无需改生产可见性）
—— **本轮未创建**（R2b 阻塞，见 §13.2；该路径是待办规格，不是已有文件）：

| 用例 | 断言 |
|------|------|
| 无 diff 且文件存在 | `file.HasDiff == true`，`UnifiedDiffText` 以 `--- a/` 开头 |
| 文件不存在 | 不变（`HasDiff == false`），不抛 |
| `RelativePath` 为空 | 跳过，不抛 |
| 路径逃出 root（`..\`） | 跳过，不读盘 |
| `workspaceRoot` 为 null / 空白 | 直接返回，不抛 |
| 已 `HasDiff` 的文件 | 不覆盖（diff 文本与调用前一致） |
| SSH 短路 | 由 VM 负责；测试直接验 VM 侧行为或标注为人工核对 |

夹具：普通单元测试即可（不涉及 WPF）；若需要临时目录，用测试内的 `Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())` 并在 `finally` 清理。

### 6.5 等价检查点（B 系列）

| # | 断言 |
|---|------|
| B1 | 新文件内 `catch (IOException)` 与 `catch (UnauthorizedAccessException)` 各 1 处，均为空体；无 `catch (Exception` |
| B2 | 新文件无 `_logger` / `App.StartupTrace` / `ShowShellToast` |
| B3 | `MainShellViewModel.Chrome.cs` 中 `WorkspaceKind.Ssh` 仍 1 处，且在被精简后的 `FillMissingWriteDiffsFromWorkspace` 内 |
| B4 | `HasDiff` / `RelativePath` 跳过条件、`rootPrefix` 越界检查逐字保留（diff 比对迁移块） |
| B5 | `UnifiedDiffGenerator.Generate(string.Empty, text, file.RelativePath)` 三实参顺序不变；`SetDiff` 计数 1 |
| B6 | `grep -rn "FillMissingWriteDiffsFromWorkspace" src` 仍 = 2（定义 + `:415` 调用点） |

### 6.6 门槛与回滚

- 门槛：B1–B6 + §6.4 用例全绿（M1）+ `dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -c Debug` 无警告新增。
- **不可**只靠 M2 合并。若当前环境无 SDK：允许把代码写进分支并**不合并**，或等 CI / 带 SDK 的机器。
- 回滚：`git revert <sha>`；无持久化副作用（只改内存中的 diff 文本）。

---

## 7. F1 / F2 / F3 护网路线图

三个上帝类的共同前提（已核实，无需再搭基建）：

- `src/Athlon.Agent.App/Athlon.Agent.App.csproj` 有 `<InternalsVisibleTo Include="Athlon.Agent.Tests" />` → internal 成员**已可测**。
- STA 夹具：`tests/Athlon.Agent.Tests/TestCollections.cs` 提供 `TestCollections.Sta`（`DisableParallelization = true`）；
  分类常量在 `tests/Athlon.Agent.Tests/TestCategories.cs`（`UsesSta` 等）。
  新文件沿用 `[Collection(TestCollections.Sta)]` + `[Trait("Category", TestCategories.UsesSta)]`。

| 类 | 规模 | 构造依赖 | 接缝裁定 | 推荐顺序 |
|----|------|----------|----------|----------|
| `SessionTurnUiController` | 7 个 partial（`.cs` 1095 行 + Activity/Streaming/TurnLifecycle/Display/Approvals/Compaction/Plan） | `(Dispatcher, Action?, Action?)`，见 `SessionTurnUiController.cs:90-93` | **现状即最优**：仓库里已有 50+ 处 `new SessionTurnUiController(dispatcher)`；不加工厂、不加接口 | **第一** |
| `TeamsPageViewModel` | 1415 行，单文件无 partial | 12 依赖（`TeamsPageViewModel.cs:44-56`），其中 `TeamRunController` 自带 5 依赖（`TeamRunController.cs:28-33`，全部可 fake） | 测试侧静态工厂 `TeamsPageViewModelFactory`（放 `tests/`，**不进 `src/`**）；禁止加 ctor 重载/internal 后门 | **第二** |
| `MainShellViewModel` | 本体 1272 行 + 9 个 partial 文件（共 10 个文件） | ctor 48 参（`MainShellViewModel.cs:108`，参数 `:109-156`），含 14 个具体 VM | **禁止整类实例化**；只做 2 个反射契约测试（见下） | **最后** |

### 7.1 待钉行为（护网范围）

- **F2（先）**：turn 生命周期与 FIFO；流式 token 合并/刷新时序（`StreamingTokenBuffer` flush）；审批队列 pending 增删与取消；
  `FILES_CHANGED` 去重与 `files:{anchor}` 发布缓存；手动 compaction 折叠仅对 `_appliedManualCompactionAuditIds` 生效；
  Plan 卡重放后回到 `TimelineOrderPolicy.Plan` 槽。
- **F3（次）**：team/member CRUD 持久化顺序与失败回滚；capability 选项同步对称性与 `_suppressCapabilitySync` 抑制；
  run 编排与 `TeamRunController.BusyChanged → IsBusy` 联动；sample seeding 只做一次；trace 订阅/退订。
- **F1（最后）**：会话切换一致性；会话删除与后台刷新竞态（`_suppressTaskListRefresh`）；12 个 bridge host 的 RPC 转发面；
  chrome/主题/本地化订阅生命周期；teams run 与 chat 互斥（`IsTeamRunActive`）；Review 路径（R2a/R2b 已覆盖）。

### 7.2 F1 的两个契约测试（零生产改动）

1. `MainShellViewModel_StillImplements_ThirteenHostInterfaces` —— 用反射断言接口名集合：
   `IDisposable`、`ISessionHost`、`INavigationService` + 9 个 `Services.Chat.I*BridgeHost`
   （`IComposerBridgeHost`/`ISidebarBridgeHost`/`IShellLayoutBridgeHost`/`ISettingsBridgeHost`/`IWorkspaceBridgeHost`/
   `IEditorBridgeHost`/`IKnowledgeBridgeHost`/`ITeamsBridgeHost`/`ISkillHubBridgeHost`）
   + `Services.ICodeBlockNoticeHost`（R1 追加，**R1 之后共 13 个接口**）。
   若断言写成「集合相等」而漏掉 `ICodeBlockNoticeHost`，这个测试在 R1 之后必红；写成「包含」则 12 个旧接口仍成立。
2. `MainShellViewModel_CtorParameterCount_DoesNotGrow` —— 断言构造参数数 `<= 48`（抽取只能减少，不能增加）。

### 7.3 为什么 F1 必须最后

- F1 的 12 个接口里多条直接转发到 F2/F3 的对象；下游边界不稳，抽出来的簇会被反复改。
- F1 会重排接口列表与 `ShowCopyNotice` 所在成员区 → 与 R1 的文件重叠，必须排在 R1 之后。
- 顺序理由链：**F2 可测性最高（零依赖构造）→ 先缩小下游 → F3 次之（12 依赖但全接口）→ F1 最后**。

### 7.4 拆分边界（每簇 ≤ 400 行）

- F2：`StreamingPresenter` / `ApprovalQueue` / `TimelineProjection` / `ModifiedFilesStaging` / `TurnLifecycleState`。
- F3：`TeamCatalogLoader`（catalog IO + 映射，无 UI）/ `TeamPersistenceService` / `TeamRunLauncher` / `SampleTeamSeeder`。
- F1：会话生命周期 / bridge 转发面 / chrome·布局·主题·本地化 / teams run / 工作区编辑器 / MCP·skill 刷新。

注意 `AGENTS.md` 硬规则 2：**partial 只减文件、不减类型**。上面每一簇都必须是**真正的类型**，不能只是再切一个 partial。

---

## 8. 执行顺序与门禁表

| 步 | 配方 | 需要 M1？ | M2 门槛 | 无测试环境可否合并 |
|----|------|-----------|---------|--------------------|
| 1 | R1 · IntroduceInterface | 否（可选） | C1–C5 | ✅ 标 `[static-verified]` |
| 2 | R2a · TeamTaskReplayScan | 否 | A1–A6 | ✅ 标 `[static-verified]` |
| 3 | R2b · WorkspaceDiffBackfill | **是** 🔒 | B1–B6 | ❌ |
| 4 | F2 护网测试 | **是** 🔒 | 新文件行数/命名 | ❌ |
| 5 | F3 护网测试 | **是** 🔒 | 同上 | ❌ |
| 6 | F1 契约测试（2 个反射测试） | **是** 🔒 | 同上 | ❌ |
| 7 | F1 分批抽取 | **是** 🔒 | 每簇行数 | ❌ |

### 8.1 执行状态（2026-12-18）

| 步 | 配方 | 状态 | 证据 |
|----|------|------|------|
| 1 | R1 · IntroduceInterface | ✅ 已执行 | C1–C5 全过；接口 11 行、Enhancer +2/−2、VM 接口列表 +1 行 |
| 2 | R2a · TeamTaskReplayScan | ✅ 已执行 | A1–A6 全过；新类 69 行、Chrome +5/−30 且全在该方法内 |
| 3 | R2b · WorkspaceDiffBackfill | 🔒 未执行 | `Services/WorkspaceDiffBackfill.cs` **不存在**（原样保留在 VM 内） |
| 4–7 | F2 / F3 / F1 护网与抽取 | ⛔ 未开始 | 需 M1；顺序见 §16 |
| — | `tests/` 未认领改动（**非本轮配方**） | ⚠ **未验证 · 待 CI** | 2 个文件 / **+196 行**（+91 / +105，纯追加 −0）；无 worker 认领、未编译、未运行。**不在本轮声明范围内**，逐项事实与处置见 §18 |

串行无环；唯一共享文件是 `MainShellViewModel.cs`（R1 只改接口列表；F1 重排该处 + 成员区），故 F1 排最后。
R1 与 R2a/R2b 文件几乎不相交（R1 = `FlowDocumentCodeBlockEnhancer.cs` + 接口列表；R2 = `MainShellViewModel.Chrome.cs`）。

**表内 `tests/` 行的含义**：工作区 2 个测试文件有未提交改动（合计 +196 行），它们**不属于** R1/R2a 的交付物，
未被任何配方包含，也从未编译/运行，因此不计入「已执行」。保留与回滚的两种处置见 §18.3。

---

## 9. 机器可复核门槛（gates）

这些是本仓库对同类抽取的硬门槛，可被下一个 agent 或脚本机械复核：

| Gate | 断言 | 检查方式 |
|------|------|----------|
| **G1** 单文件 ≤ 400 行 | 新增 `.cs` 文件行数 ≤ 400（`wc -l` / 编辑器行数） | 新建文件后计数 |
| **G2** 单类单一变化原因 | 新类型 ≤ 3 个公开/内部方法；不混合 IO 与 UI（R2a：0 IO/UI；R2b：0 UI） | 读新文件标题 + 方法列表 |
| **G3** 一个模块一个门面 | 新 `Services` 类型被引用文件数 ≤ 2（定义 + 调用点） | `grep -rln "<TypeName>" src` |
| **G4** 跨层引用禁止清单 | `src/Athlon.Agent.App/Services` 中 `ViewModels.MainShellViewModel` = 0（按**全限定字面量**计；`Services` 内用非限定写法 `MainShellViewModel` 的仍有 1 处真实代码依赖 + 4 个文件 5 处仅注释提及，例外登记见 G12）；`Athlon.Agent.Core` 中 `System.Windows` = 0；`Athlon.Agent.Infrastructure` 中 `Athlon.Agent.App` = 0 | `grep -rn` 上述三条 |
| **G5** 公开 API 不变 | 改动文件内 `public` 声明数不变（新增接口文件除外） | diff 中 `public` 行计数 |
| **G6** 不新增异常/日志路径 | diff 中 `catch` 与 `_logger.`/`App.StartupTrace` 新增行数 = 0 | `git diff` 计数 |
| **G7** 接口可见性自洽 | 新建接口必须 `public`，且实现方为 public 类型（防 CS0061） | 读实现类型声明的访问修饰符 |
| **G8** 静态验证提交 | 无 M1 的 commit message 必带 `[static-verified]` | `git log --grep` |

---

## 10. 回滚总则

1. 一步一 commit（**一步** = 一份配方的一个变换步骤或一份完整配方）。
2. 优先 `git revert <sha>`，不做手工反向编辑。
3. R1 / R2a / R2b 均无持久化副作用（不改设置、不写库、不改会话文件），revert 即完全复原。
4. 若一步已混入多个配方：先 `git revert` 整条 commit，再按配方拆开重做，不要“部分回滚”。
5. 回滚后必须重跑该步的 M2 门槛（证明回到起点），不得只凭记忆。

---

## 11. 与上一轮交接稿的偏差校正（防复述错误）

以下是本轮实测纠正，**以本节为准**：

| 旧稿说法 | 实测 |
|----------|------|
| 落点文件 `Chrome.cs`，行 423/486/501/539 | 文件是 `src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs`；423/486/501/539 四个锚点行号正确 |
| `MainShellViewModel` ctor 47 参 | **48 参**（`MainShellViewModel.cs:108` 起，`:109-156` 逐项计数） |
| `FlowDocumentCodeBlockEnhancerTests` 9 个 `[Fact]` | **10 个** |
| `InternalsVisibleTo` 在 csproj:58 | 在 `Athlon.Agent.App.csproj` 的独立 `<ItemGroup>` 中（用符号定位，别记行号） |
| R2 是一个抽取动作 | 必须拆 R2a（纯函数，M2）/ R2b（IO，🔒M1） |
| F4 落点 `Services/ReviewFilesPresenter` | **否决**（4 依赖构造，改动面失控） |

---

## 12. 事实来源（团队记忆，不在仓库内）

| 内容 | memory key |
|------|-----------|
| 诊断与候选清单 | `structure_findings` |
| 仓库测绘（分层、热点、测试基线） | `repo_map` |
| 测试基线、环境实测、M1 命令原文 | `test_harness`（v2） |
| 本手册的配方来源（R1/R2/F1/F2/F3 裁定） | `refactor_plan`（v2）+ `refactor_plan.guardnet` |
| 本轮执行结果（谁改了什么） | `refactor_results` |
| 本轮静态审查结论与门槛实测 | `verify_report`（v2 起） |
| 本轮文档冻结与门槛（本文档的产出记录） | `maintainer_docs` |
| 环境探测与 CI 触发方式 | `toolchain_probe`（pinned） |
| 「静态审查模式」的用户决策与约束 | `decision_static_mode` |

> 记忆是会话级黑板上的一次性结论；**仓库以本文与源码为准**。若两者冲突，先按源码核实，再回来更新本文。

---

## 13. 执行结果（2026-12-18）：改了什么、没改什么

### 13.1 已执行

| 配方 | 落地文件 | 规模 | 关键 diff |
|------|----------|------|-----------|
| R1 | **A** `src/Athlon.Agent.App/Services/ICodeBlockNoticeHost.cs` | 11 行，`public interface`，单成员 | `void ShowCopyNotice(string message);`（契约：不得抛） |
| R1 | **M** `src/Athlon.Agent.App/Services/FlowDocumentCodeBlockEnhancer.cs` | +2 / −2 | `is ViewModels.MainShellViewModel vm` → `is ICodeBlockNoticeHost noticeHost`；`vm.ShowCopyNotice(...)` → `noticeHost.ShowCopyNotice(...)`。**无新增 `using`**（同命名空间）；非空守卫、`Clipboard.SetText` 先后顺序、HTML 预览分支逐字未动 |
| R1 | **M** `src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs` | +2 / −1 | 只在接口列表追加 `Services.ICodeBlockNoticeHost`；实现体 `:1222` 零改动 |
| R2a | **A** `src/Athlon.Agent.App/Services/TeamTaskReplayScan.cs` | 69 行，`internal static` | `ResolveAnchor` / `IndexOfAnchor` / `CollectTaskIdsAfter` 三个纯函数；仅 `using Athlon.Agent.Core;` |
| R2a | **M** `src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs` | +5 / −30 | `TryCollectTeamFilesForReview` 方法体改为调用上述 3 个纯函数；`_session.Id` 守卫、`MergeByPath`、`RememberPublishedTurnFiles`、`TeamChatArtifacts` 调用**留在 VM** |

改动合计 5 个文件（2 新增 + 3 修改），全部落在 `src/Athlon.Agent.App/`；`src` 其余项目零改动。

> **更正：上一版这句写的是「`tests/` 零改动」，与工作区事实不符。**
> 交付物本身不含 `tests/`（`refactor_results` 只登记上述 5 个 `src/` 文件），
> 但工作区另有 2 个测试文件的未提交改动（**+196 / −0**，无 worker 认领、未编译、未运行），
> 既不是 R1/R2a 的产出，也不被任何配方包含 —— 逐项事实、R1/R2a 兼容性判定与两种处置见 §18。

调用点保持不变的核对（便于下一个 agent 判断「是否被顺手重排」）：
`OnReviewFilesRequested` 仍是 VM 编排；`TryCollectTaskFilesForReplay` 的调用仍在
`MainShellViewModel.Chrome.cs`；`TeamChatArtifacts` 的定义与其它调用点未动。

### 13.2 🔒 未执行

**R2b · `WorkspaceDiffBackfill`** —— 代码**从未创建**（`src/Athlon.Agent.App/Services/WorkspaceDiffBackfill.cs` 不存在），
`FillMissingWriteDiffsFromWorkspace` 原样留在 `MainShellViewModel.Chrome.cs`。

原因（详见 ADR 0002）：

1. 该块唯一可观察行为是「Review 面板里有没有 diff」，文件不存在/权限不足时**静默退化**，
   静态门槛（grep / diff）判不了这条路径行为未变；
2. 搬动会重新安排两个空 catch（`IOException` / `UnauthorizedAccessException`）的位置与作用域，
   属于可观察语义改变；
3. `decision_static_mode` 第 6 条把「File IO + 静默吞异常路径」排除在本轮之外。

解除条件：有 .NET 10 SDK → **先**在未重构代码上写 `WorkspaceDiffBackfillTests`（§6.4 的 7 条用例）跑绿 →
再搬 → B1–B6 + 构建无新增警告。

### 13.3 逐文件回滚

R1 与 R2a 无持久化副作用（不改设置、不写库、不改会话文件），回滚即完全复原。
**注意顺序**：`MainShellViewModel.Chrome.cs` 引用 `TeamTaskReplayScan`，
所以回滚 R2a 必须先恢复 Chrome.cs、再删新类，否则中间态编译不过（有 SDK 的环境会立刻看到）。

```powershell
# R2a（先恢复调用方，再删被搬出的类型）
git checkout -- src/Athlon.Agent.App/ViewModels/MainShellViewModel.Chrome.cs
del src\Athlon.Agent.App\Services\TeamTaskReplayScan.cs

# R1（同理：先恢复 Enhancer 与 VM，再删接口）
git checkout -- src/Athlon.Agent.App/Services/FlowDocumentCodeBlockEnhancer.cs `
                src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs
del src\Athlon.Agent.App\Services\ICodeBlockNoticeHost.cs
```

若两步已各自成 commit，优先 `git revert <sha>`；回滚后分别重跑 §3.4 的 C1–C5 与 §5.4 的 A1–A6，
确认新符号归零、旧引用复原（不要只凭记忆）。

### 13.4 本轮**未**验证的东西（别误读为已覆盖）

- 没有执行过 `dotnet build` / `dotnet test` / `msbuild`（本机无工具链，且 PowerShell 被组策略封禁）。
- R1 的**正向通知路径**（真的弹出「已复制」）**零测试覆盖**：测试环境里 `Application.Current?.MainWindow` 为 `null`。
- R2a 的三个纯函数与 `TryCollectTeamFilesForReview`（private）**零测试覆盖**。
- 提交卫生：唯一**未认领**的脏文件是 2 个 `tests/` 文件（清单与事实见 §18）；`AGENTS.md`、`CONTRIBUTING.md`、
  `README.md` 与 `docs/` 下的改动属本轮文档交付物。`tests/` 的改动**不要**混进 `[static-verified]` commit
  （拆分方式见 §18.3 处置 A），否则 CI 首跑红灯时无法归因到 src 还是 tests。

---

## 14. 补跑清单（拿到 SDK 或 CI 时，按序执行）

### 14.1 触发 CI（唯一机器验证通道）

`ci.yml` **没有** `workflow_dispatch`，Actions 页面不会有 Run workflow 按钮。触发方式只有两种：

1. 把改动推到特性分支，然后**开 PR 到 `main`**（`pull_request` 事件）；
2. 或让改动随 `push` 进入 `main` / `master` / `develop`。

Workflow 名 `CI`，唯一 job 的 `name` 是 **`Build`**（`runs-on: windows-latest`，`timeout-minutes: 90`）。
在 PR 的 checks 里应看到 **CI / Build**。

### 14.2 CI 步骤（原文照抄 `.github/workflows/ci.yml`，勿改写）

```yaml
- name: Build web SPAs
  shell: pwsh
  run: ./tools/build-web.ps1

- name: Restore
  run: dotnet restore Athlon.Agent.slnx

- name: Build Debug
  run: dotnet build Athlon.Agent.slnx --configuration Debug --no-restore

- name: Build Release
  run: dotnet build Athlon.Agent.slnx --configuration Release --no-restore

- name: Test Release
  run: dotnet test Athlon.Agent.slnx --configuration Release --no-build --logger "console;verbosity=normal" --blame-hang-timeout 20m --blame-hang-dump-type mini
```

（缩进按 YAML 层级；命令与 `run:` 内容逐字未改。）

**预期信号与能证明什么**

| 步骤 | 绿灯说明什么 | 红灯优先怀疑 |
|------|-------------|-------------|
| Restore / Build Debug / Build Release | **这是唯一能推翻「未编译」结论的通道**：至少证明 5 个改动文件能编译（含 `is ICodeBlockNoticeHost` 的命名空间解析、public 接口实现、无重复成员） | 先看 `ICodeBlockNoticeHost` / `TeamTaskReplayScan` / `MainShellViewModel.cs` 接口列表 / `Chrome.cs` 方法体 |
| Test Release | 既有测试未被破坏 | 现有测试对 R1/R2a **零覆盖**，绿灯**不**证明新行为正确 |

### 14.3 本地最窄命令（有 SDK 时，按 §2.3 / M1）

```powershell
# 1) 最小编译面
dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -c Debug

# 2) 两个最相关的既有测试类（已核实存在）
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug --filter "FullyQualifiedName~FlowDocumentCodeBlockEnhancerTests"
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug --filter "FullyQualifiedName~TeamChatArtifactsTests"

# 3) 全量（合并前）
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug
```

测试类位置（已核实）：`tests/Athlon.Agent.Tests/FlowDocumentCodeBlockEnhancerTests.cs`、
`tests/Athlon.Agent.Tests/Teams/TeamChatArtifactsTests.cs`。
应用正在运行、输出 DLL 被占用时改用 `-p:OutDir=.\artifacts\verify\out\`（见 `CONTRIBUTING.md`）。

### 14.4 建议新增的护网（**需 SDK，本轮未写、未落地**）

| 目标 | 建议用例 |
|------|----------|
| `TeamTaskReplayScan`（新类） | 7 例：`Ordinal` 前缀剥离 / 锚点缺失返回 `-1` / 首命中即停 / 遇 `User`·`Compaction` 前停 / 空白内容跳过 / `OrdinalIgnoreCase` 去重 / 出现序保持 |
| `ICodeBlockNoticeHost` 正向通知 | STA 下 `Application.Current.MainWindow = new Window { DataContext = fake }`，断言 `ShowCopyNotice` 被调用 1 次 |

纪律：新测试必须**先在被测代码未重构时跑绿**（护栏先证明自己会响），再合并抽取。

### 14.5 为什么这个风险被接受（知情决定）

- 用户明确选择「方案 2 · 静态审查模式」（`decision_static_mode`），风险由**人工审查**承担——
  不是「没人发现没编译」，而是「已知没编译、用可机械复核的静态断言替代编译器」。
- 本轮改动面极小（5 文件 / 2 行逻辑 / 69 行新类），且每条断言都能用 `grep` / `diff` / 行数复核，
  不依赖人眼通读 1200 行。
- 公开 API 未破坏（`ShowCopyNotice` 仍是 `public`，成员零改动），新接口是**新增**而非替换。
- 有兜底：CI 是唯一机器通道，第一次 PR 就会暴露编译错误；commit 带 `[static-verified]` 便于日后追溯「这步从未编译过」。
- **不接受的**：R2b、F1/F2/F3 —— 它们的错误模式无法用静态断言覆盖（§13.2、§16）。

---

## 15. ADR 索引

| ADR | 决策 | 被否方案（摘要） |
|-----|------|------------------|
| [`docs/adr/0001`](../adr/0001-narrow-host-interface-for-code-block-copy-notice.md) | 用窄接口切断 `Enhancer → MainShellViewModel` | 构造注入 / 静态可变属性 / 事件订阅 / 复制提示逻辑进 Enhancer |
| [`docs/adr/0002`](../adr/0002-split-f4-into-r2a-and-r2b.md) | F4 拆 R2a（已落地）+ R2b（🔒 阻塞） | 整体抽 `ReviewFilesPresenter` / 只做 R2b / 无 SDK 先写不合并 / 合并两个空 catch |

索引与命名约定：`docs/adr/README.md`。新增 ADR 必须同时在该索引加行。

---

## 16. 下一轮路线图：F2 → F3 → F1（护网优先），F6 / F7 待办

### 16.1 顺序（沿用 §7.3 的理由，不放宽）

| 顺序 | 目标 | 前置 | 允许合并的条件 |
|------|------|------|----------------|
| 1 | **F2** `SessionTurnUiController` 护网 | R1 + R2a 已合并 | 新测试文件必须先在未重构代码上跑绿（M1）；`🔒` |
| 2 | **F3** `TeamsPageViewModel` 护网（测试侧静态工厂放 `tests/`） | F2 完成 | 同上；禁止给 `src/` 加 ctor 重载/internal 后门 |
| 3 | **F1** 契约测试（2 个反射测试）+ 分批抽取 | F2/F3 绿 + R1 已合并 | 同上；`MainShellViewModel` **禁止整类实例化** |

**F1 必须在 F2/F3 护网完成之后**：F1 的 12 个接口里多条直接转发到 F2/F3 的对象，下游边界不稳时抽出的簇会被反复改；
且 F1 会重排 `MainShellViewModel.cs` 的接口列表与成员区——与 R1 的同文件改动冲突。

**无 SDK 期间不得启动**：R2b、F1/F2/F3 的任何抽取动作（测试写不绿 = 护栏没有证明自己会响）。
可以先做的只有：读代码、写失败用例清单、把配方行号刷新到最新 `grep`。

### 16.2 待办（**未开始，需先量化再动手**）

| 项 | 目标 | 当前已知 | 为什么先量化 |
|----|------|----------|--------------|
| **F6** | 命名空间层面的**双向依赖最小割边** | `Services` 仍有 1 条具体类型边：`MainWindowShutdownCoordinator.TryCloseAsync(Window, MainShellViewModel, CancelEventArgs)`；R1 已消掉 Enhancer 那条 | 割边要先有完整边表（谁 ↔ 谁、几处、是否 XML-doc 假阳性），否则容易把注释 `cref` 当编译依赖 |
| **F7** | 主题令牌**三源**收敛 | 三处来源：`DarkAppThemePalette` / `LightAppThemePalette` 常量、`UiChromeColors` 派生、代码/XAML 里直写的 `#RRGGBB` | 先清点残余写死点数量与位置，再决定是收进调色板还是收进 `ThemeBrushResolver`；无量化就重构 = 赌 |

两条都**不阻塞** F2→F3→F1 主线，但都会改变同一批 UI 文件，建议排在 F1 之后或与之错开文件。

---

## 17. 本轮新增/收紧的可机检门槛（gates）

与 §9 的 G1–G8 并存；新增项由本轮的实际改动推导，可被脚本或下一个 agent 机械复核。

| Gate | 断言 | 检查方式 |
|------|------|----------|
| **G9** 大文件白名单冻结 | `CONTRIBUTING.md` › Architecture Rules 第 7 条表内文件行数**不得变大**；未列出的文件 ≥800 行时同样冻结 | 逐文件行数计数（编辑器 gutter / `file_read` 的 `total_lines`） |
| **G10** 纯函数类禁 IO/UI/异步 | 新增纯函数抽取类内 `System.IO` / `System.Windows` / `async` / `await` / `try` / `catch` = 0 | `grep -n` 六个关键字 |
| **G11** 窄接口单成员 | `ICodeBlockNoticeHost` 只有 1 个成员；加成员必须先有 ADR 修订 | 读接口声明 |
| **G12** `Services` 不得依赖具体 VM | `src/Athlon.Agent.App/Services` 内 `ViewModels.MainShellViewModel` = 0；唯一已知例外是 `MainWindowShutdownCoordinator`，新增例外需 ADR | `grep -rn "ViewModels.MainShellViewModel" src/Athlon.Agent.App/Services` |
| **G13** 全新文件 ≤ 400 行 | 本轮两个新类型 11 / 69 行；后续抽取目标同限 | 行数计数 |

---

## 18. `tests/` 未认领改动（2 文件 / +196 行）：事实、兼容性判定与两种处置

> 本节是 §13.1 更正句的展开，也修正「本轮 `tests/` 无改动」这类失真说法。
> 写法约定：只登记**可复核的事实**（路径、行数、行号、命令原文），不推断作者身份、不猜测动机。
> **本节不声称**这两个文件能编译或能通过 —— 只登记它们存在且从未被验证。

### 18.1 逐项事实

| 文件（现总行数） | 规模 | mtime（本地） | 相对 src 改动 | 认领状态 | 编译 / 运行 |
|---|---|---|---|---|---|
| `tests/Athlon.Agent.Tests/FlowDocumentCodeBlockEnhancerTests.cs`（389 行） | **+91 / −0** | 2026-12-18 09:38 | 早于 src 改动 09:56 | 无任何 worker 认领 | **未编译、未运行** |
| `tests/Athlon.Agent.Tests/Teams/TeamChatArtifactsTests.cs`（416 行） | **+105 / −0** | 2026-12-18 09:39 | 早于 src 改动 09:56 | 无任何 worker 认领 | **未编译、未运行** |

**纯追加**：两文件删除行均为 0（`git diff --numstat` → `91 0` / `105 0`），`tests/` 下无 `??` 新文件、
无 `diff-filter=D` 删除文件 ⇒ 既有断言一条未改写、未放宽，新断言是叠加关系。
来源：`delivery_audit`（本轮唯一能执行 `git status` / `git diff` 的审计会话）。

**激励事件（为什么本节存在）**：mtime 09:38/09:39 早于 src 改动 09:56，且 `refactor_results` 只登记 5 个
`src/` 文件、`test_harness`（v2）明确写「未新增任何测试」⇒ **没有任何 worker 认领这 196 行**。
这与 `decision_static_mode` 第 2 条（无工具链不得新写测试 = 可编译性无法验证）直接冲突。

**行号实测**（本会话用 `file_read` / `grep_files` 复核，非照抄）：

- `FlowDocumentCodeBlockEnhancerTests.cs`：新增 `[Fact]` 在 `:275` 与 `:297`（方法声明 `:276` /
  `:298`：`Card_header_has_right_docked_copy_button_without_preview_for_non_html_language`、
  `Card_header_adds_preview_button_for_html_language`）；新增 `private static` helper
  `BuildCardBorder`（`:332`）与 `FindCardHeaderButtons`（`:348`）。文件现有 `[Fact]` 共 **10 个** ⇒ 既有基线 **8 个**（口径提醒见 §18.4）。
- `Teams/TeamChatArtifactsTests.cs`：新增 10 个 `TryParseTeamTaskIdFromContent_*` characterization 测试，
  方法声明行 `:56` / `:66` / `:76` / `:86` / `:96` / `:108` / `:118` / `:128` / `:138` / `:148`；
  既有的 `:42`（`..._ParsesQueryAndPathForms`）与 `:167`（`FormatStepMarkdown_IncludesBody`）未改动。

### 18.2 与 R1 / R2a 的兼容性（引自 `tests_provenance_audit`，逐条判定）

判定口径：审计会话同样**没有 .NET 工具链**，结论是**静态逐符号论证**，不是构建或测试结果。

**R1（`Services/ICodeBlockNoticeHost`）—— 不会使新断言失效**

| 判项 | 结论 | 证据出处 |
|---|---|---|
| 新断言是否触及 `DataContext` / `Click` / `Clipboard` / `MainShellViewModel` | **否**（对该文件 `findstr` 上述 4 个词 → 0 命中） | `tests_provenance_audit` › 2) |
| R1 是否改变卡片头部结构 | **否**：R1 只改 `FlowDocumentCodeBlockEnhancer.cs:460`（`is ICodeBlockNoticeHost`）与 `:462`（调用），两行都在 `copyButton.Click` lambda 内；头部构造 `:456-500`（按钮 / `DockPanel` / `Dock.Right`）逐字未动 | 同上；辅证 `verify_report` › 1) 位置/时序 PASS |
| 因此 R1 是否让某条新断言变红 | **不会**：新测试只断言头部结构，从不触发 `Click` | `tests_provenance_audit` › 2) |

**R2a（`Services/TeamTaskReplayScan`）—— 不会使解析断言失效（但有 TestGap）**

| 判项 | 结论 | 证据出处 |
|---|---|---|
| 10 条断言锁的是被搬动的代码吗 | **不是**：全部针对 `TeamChatArtifacts.TryParseTeamTaskIdFromContent`（`src/Athlon.Agent.App/Services/TeamChatArtifacts.cs:213`，本会话已核对该签名），该文件不在本轮 `git status` 的 M 列表 ⇒ 锁的是未改动的解析规则 | `tests_provenance_audit` › 3) |
| 断言与实现是否一致（`OrdinalIgnoreCase` 前缀 / `query` 规则 / `path` 回退 / 失败分支） | **一致**：逐条手算比对 `TeamChatArtifacts.cs:213-266`（`:222` 前缀忽略大小写、`:246` 保留 id 大小写、`:231`/`:235`/`:241`/`:251` query 规则、`:259`/`:264` path 回退、`:215`/`:255`/`:260` 失败分支） | `tests_provenance_audit` › 3) |
| R2a 是否使任一条解析断言失效 | **不会**：R2a 搬走的是 `MainShellViewModel.Chrome.cs` 内的扫描循环，解析器签名与实现零改动 | 同上 |
| 新测试是否覆盖被抽取的 `TeamTaskReplayScan` | **否（TestGap）**：`tests/` 内 `TeamTaskReplayScan` 0 命中；最后一条测试自述 "Locked so the F4 extraction cannot silently change it"，只锁解析器，**不锁**被抽取的循环规则（`Ordinal` 前缀剥离 / 锚点首命中 `break` / `User`·`Compaction` 前 `break` / 空白跳过 / `OrdinalIgnoreCase` 去重 / 出现序） | `tests_provenance_audit` › 3) |

**静态可编译性抽查（审计结论，不是编译器结论）**：引用的类型 / 方法 / 签名 / `usings` / 资源键全部存在且匹配 ——
`FlowDocumentThemeNormalizer.Normalize(FlowDocument, ContextMenu?, IReadOnlyList<FencedBlockInfo>?, bool)`（具名参数 `contextMenu:` 匹配）、
`MarkdownDisplayNormalizer.NormalizeForDisplay` / `.ExtractFencedBlocks`、`Strings.Get` 的 `Chat_Copy` 与 `Markdown_PreviewButton`、
`InternalsVisibleTo Athlon.Agent.Tests`（`TeamChatArtifacts` 为 internal 仍可调用）、10 个方法名互异（无 CS0111）。
全库无 `TreatWarningsAsErrors` / `WarningsAsErrors` / `EnforceCodeStyleInBuild`，CI 也**没有** `/warnaserror`
⇒ 警告不会把 CI 变红。**残余风险（低）**：`Dock` 的解析无编译器背书；2 条 STA 测试的运行期行为未验证。

### 18.3 两种处置（互斥，任选其一）

#### 处置 A · 保留并让 CI 单独验证（**推荐**；`tests_provenance_audit` verdict = PASS）

前提：CI 是唯一机器验证通道（§14.1：`ci.yml` 没有 `workflow_dispatch`，只能靠 push / PR 触发，job 名 **CI / Build**）。
关键纪律：**把 src 与 tests 拆成两个 commit、两次 push**，否则 CI 首跑红灯无法归因到具体一方。

1. 第一个 commit 只含 `src/` + `docs/`（按 §10 一步一 commit），推分支 → 开 PR 到 `main`，等 CI 绿：

   ```powershell
   git checkout -b refactor/round-01-static
   git add src docs AGENTS.md CONTRIBUTING.md README.md
   git commit -m "refactor(round-01): narrow copy-notice host + extract team task replay scan [static-verified]"
   git push -u origin refactor/round-01-static   # 开 PR 到 main，等 CI / Build 绿
   ```

2. 绿灯后**单独**一个 commit 只含两个测试文件，再 push 一次：

   ```powershell
   git add tests/Athlon.Agent.Tests/FlowDocumentCodeBlockEnhancerTests.cs tests/Athlon.Agent.Tests/Teams/TeamChatArtifactsTests.cs
   git commit -m "test: lock code-block card header + team task id parsing (unverified locally)"
   git push
   ```

3. 第二步回红 → 先确认错误只落在这两个文件（编译错是 CS####；运行期错应是 2 条 STA 用例），
   再用处置 B 的 `git checkout --` 剔除并重推。
4. 有 SDK 时的最窄本地复核（顺序固定，勿跳）：

   ```powershell
   dotnet build tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug
   dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug --filter "FullyQualifiedName~FlowDocumentCodeBlockEnhancerTests"
   dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Debug --filter "FullyQualifiedName~TeamChatArtifactsTests"
   ```

**后果**：保留下一轮的现成护网种子 —— 卡片头部结构断言 2 条 + `TryParseTeamTaskIdFromContent` characterization 10 条（合计 196 行），
下一轮 F4 / F2 可在此基础上补 `TeamTaskReplayScanTests`，不必从零写。
**代价**：CI 首跑的红灯可能来自这批未认领文件，必须按第 1–3 步拆开归因；且这两个文件在本地从未编译过。

#### 处置 B · 回滚（审计判 FAIL，或不想把未认领改动混进交付时）

```powershell
git checkout -- tests/Athlon.Agent.Tests/FlowDocumentCodeBlockEnhancerTests.cs tests/Athlon.Agent.Tests/Teams/TeamChatArtifactsTests.cs
```

**后果（如实写，不美化）**：

- 丢掉 **+196 行**现成测试（`Card_header_*` 2 条 + `TryParseTeamTaskIdFromContent_*` 10 条）；下一轮需**重写**，不是「以后再补」。
- `TeamTaskReplayScan` 回到**零覆盖**状态（§14.4 的 7 例仍需从零写）。R2a 的静态论证**不因此失效** —— `tests/` 本就不在交付物内。
- `git checkout --` **不可撤销**未提交改动（IDE 的 local history 是唯一可能的补救）；执行前先 `git diff -- tests` 存档。
- **禁止**用 `git checkout -- .` / `git checkout .` 做这件事：会把 `src/` + `docs/` 的本轮改动一起抹掉。逐文件回滚见 §13.3。

#### 被否方案：先混在一个 commit 里，红灯后再「部分回滚」

`git revert <sha>` 是按 commit 回滚的，无法只挑出 2 个测试文件；只能手工反向编辑或再叠一个或多个 commit，
违反 §10「不做手工反向编辑」。所以只有两条路：一次都保留（处置 A，两个 commit 分开 push），或先剔除（处置 B）。

### 18.4 口径提醒（下一个 agent 容易踩的三处）

1. 引用 `FlowDocumentCodeBlockEnhancerTests` 的 `[Fact]` 数量时：**当前 10 个 = 既有 8 + 未认领 2**。
   §11 表内「实测 10 个」是**当前总数**（写于这两个文件已被改动之后），不要当基线用。
2. 本节被三处引用：§8.1 的 `tests/` 行、§13.1 的更正句、§13.4 的提交卫生条。改本节时同步这三处，反之亦然。
3. 事实来源清单：`tests_provenance_audit`（兼容性逐条判定）、`delivery_audit`（git 事实：numstat / mtime / `git status`）、
   `refactor_results`（src 5 文件清单，用于反证无认领）、`test_harness`（v2，「未新增任何测试」）、
   `decision_static_mode`（第 2 条禁令）。本节作者会话**无 shell**，所有 git 数值均转引自 `delivery_audit`，非本会话复跑。
