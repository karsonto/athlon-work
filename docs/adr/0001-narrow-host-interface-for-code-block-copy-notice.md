# ADR 0001 · 用窄接口切断「代码块复制提示」对 MainShellViewModel 的具体类型依赖

- **状态**：已采纳（2026-12-18，静态验证；**未编译、未跑测试**）
- **代号**：R1 / F5 IntroduceInterface
- **改动面**：2 个新类型文件之外，2 行逻辑 + 1 行接口列表
- **关联**：[`../refactor/round-01-plan.md`](../refactor/round-01-plan.md) §3、§13

## 背景

`Services/FlowDocumentCodeBlockEnhancer.cs` 是 `Services` 层的**静态**服务，在代码块卡片的复制按钮回调里
通过 `Application.Current?.MainWindow?.DataContext is ViewModels.MainShellViewModel vm` 判定宿主，
以便调用 `vm.ShowCopyNotice(...)` 弹「已复制」提示。

这形成一条 **Services → ViewModels 的具体类型依赖**（反向分层）：服务层知道上层 ViewModel 的名字，
任何 `MainShellViewModel` 的改名/拆分类都会波及渲染路径，也让 `Services` 无法脱离 UI 宿主复用。

约束：

- 宿主唯一来源是 `MainWindow.xaml.cs` 的 `DataContext = _viewModel`，没有第二个注入点。
- Enhancer 是静态类，调用点分散在渲染路径，**不适合**新增构造参数/wiring。
- `MainShellViewModel` 是 `public` 类型；若接口为 `internal`，实现会触发 **CS0061**（这条是 C# 语言规则，
  与是否安装 SDK 无关）。

## 选择

1. 新增 `Services/ICodeBlockNoticeHost.cs`（`public interface`，单成员 `void ShowCopyNotice(string message);`，
   契约明确「必须不抛」）。
2. `MainShellViewModel` 在接口列表追加 `Services.ICodeBlockNoticeHost`（成员零增删改，实现体零改动）。
3. Enhancer 的判定从具体类型改为该接口：`is ICodeBlockNoticeHost noticeHost`，
   调用改为 `noticeHost.ShowCopyNotice(...)`。

接口与 Enhancer 同命名空间（`Athlon.Agent.App.Services`），因此**不需要新增 `using`**；
`DataContext` 解析路径、守卫条件、`Clipboard.SetText` 调用顺序全部保持不变。

## 被否方案

| 方案 | 否决理由 |
|------|----------|
| 给 Enhancer 注入构造参数/字段 | 静态类；`Enhance` 的调用者遍布渲染路径，改动面与风险远超收益，还要新增 wiring |
| 加静态可变属性 / 静态委托 | 全局可变状态，跨测试污染；生产端仍需新增 wiring；生命周期无人负责 |
| 改成事件订阅 | 需要订阅方生命周期管理与退订，收益为负；且 Host 唯一仍是 `DataContext` |
| 把提示逻辑复制进 Enhancer | 复制 UI 职责；toast 归属与主题/本地化资源会分裂 |
| 直接调用 `Application.Current.MainWindow` 上的具体窗口类型 | 只是把依赖从 VM 换成 Window，方向仍然是反的 |

## 边界与禁改点

改这段代码前先读本节，**不要顺手**：

- `BuildCard` 内的 **非空守卫**（`!string.IsNullOrEmpty(codeText)`）与 `Clipboard.SetText` **先于**通知判定——
  时序是行为的一部分，不要合并、不要提前。
- `IsHtmlLanguage` 分支与 `HtmlPreviewWindow` 预览路径逐字未动，不属于本决策范围。
- **不要给 `ICodeBlockNoticeHost` 加成员**：单成员是刻意的（窄接口 = 一个变化原因）。
  需要更多宿主能力时另开接口，而不是把接口养成第二个 `MainShellViewModel`。
- 不要为测试在 `src/` 加静态接缝；测试侧用 STA + `Application.Current.MainWindow = new Window { DataContext = fake }`。

## 依据（静态等价，未编译）

| 断言 | 结果 |
|------|------|
| `src` 内 `ICodeBlockNoticeHost` 命中 = 3（声明 / `is` 判定 / 接口列表） | 通过 |
| `Services/` 内 `ViewModels.MainShellViewModel` = 0 | 通过（按**全限定字面量**计，全 `src` 均为 0） |
| 实现成员未移动：`git diff -U0 MainShellViewModel.cs` 仅接口列表 1 个 hunk | 通过 |
| Enhancer diff = +2/−2 且**无新增 `using`** | 通过 |
| 同文件 `Clipboard.SetText` 1 处、`FlowDoc_CopyNotice` 1 处（文案/剪贴板路径未变） | 通过 |
| 可见性自洽：`public` 接口 + `public` 实现类（无 CS0061/CS0535/CS0737） | 通过 |
| 新接口与配方 §3.2 逐字一致（11 行、CRLF、无 BOM、无尾随空白） | 通过 |

**未覆盖**：正向通知路径没有自动化测试（测试环境 `Application.Current?.MainWindow` 为 `null`）；
本决策**没有**被 `dotnet build` / `dotnet test` 验证过。补跑命令见配方 §14。

## 回滚方式

无持久化副作用，回滚即完全复原：

```powershell
git checkout -- src/Athlon.Agent.App/Services/FlowDocumentCodeBlockEnhancer.cs `
                src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs
del src\Athlon.Agent.App\Services\ICodeBlockNoticeHost.cs
```

（若该决策已单独成 commit，优先 `git revert <sha>`。）

回滚后按配方 §3.4 的 C1–C5 重跑一遍静态门槛，确认 `ICodeBlockNoticeHost` 归零、`is ViewModels.MainShellViewModel` 复原。
