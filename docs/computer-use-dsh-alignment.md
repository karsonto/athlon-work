# Computer Use — dsh 对齐设计与落地顺序

参照实现：`D:\PROJECT\deepseek-harness\packages\computer-use`（下称 dsh）。
本文只记录**已经决定的映射**和**顺序**，实现细节随各阶段 PR 更新。

## 1. dsh 的结构（作为目标）

| 层 | dsh 组件 | 职责 |
|---|---|---|
| 注册 | `computer-use` | 单一 provider 槽位，`register(name)`，第二个注册失败 |
| 共享库 | `cua` | 应用/窗口**对象模型**、consent、工具注册、提示词、坐标、held inputs |
| Provider | `cua-windows` | 独立 .NET helper 子进程，UI Automation + Win32，stdio 协议 |
| 附加 | `cua-animations` / `app-cast` | 操作高亮动画、窗口预览 |
| 外服 | `cua-mcp` | 把 CUA 作为 MCP stdio server 暴露 |

### 工具面（`cua/src/api.ts` 实测方法集）

```text
CuaApi    : getCapabilities, listApps, findApps, getState, getApp(selector)
CuaApp    : appHandle, launch, activate, getWindows, getWindow(id)
  └ CuaSurface : show, getAccessibilityTree, listActions, getActionSchema,
                 performAction, invoke, setValue, selectText,
                 typeText, paste, pressKey, sendKeyEvent
CuaWindow : windowId, getScreenshot, mouseMove, toggleMouse, click, scroll, drag
```

两种暴露模式：`raw`（原生工具，按 preset 命中）与 `program`（`cua_run_code`，持久 TS 环境，app/window 对象跨调用保留，dsh 默认）。

### 授权模型

按**应用身份**持久化 always-allow / always-deny（`application-access.ts` 37KB + `permission-store.ts` + `first-use.ts`），首次使用问人，可行撤销与重试；事件 `cua/operation-submit`、`cua/operation-prepare`（指针输入等监听器，text/paste 会把文本交给监听器）。

## 2. 本项目现状（P0 基线）

| 维度 | 现状 |
|---|---|
| 工具面 | `computer_observe` / `computer_interact` / `computer_wait`（无状态 + `frame_id`） |
| 执行体 | 同进程 `ComputerUseAutomationHost`（WPF 内直接 UIA/Win32） |
| 授权 | 工具级 `RequiresApproval`（审批卡） |
| UI | 右侧 workspace `computeruse` 入口 → `StartComputerUseOverlayCommand` |

已完成的 UX 改造（见 git 历史）：

- 主窗不再最小化，CU 激活时用户可继续在 chat 里工作；
- 观察窗缩为右下角小屏、不抢焦点（`ComputerUseOverlayWindow`，`DefaultWidth=420`）；
- chat 页面输入即可驱动 CU（`ChatPageViewModel.SendAsync` 携带 `computerUseActive`）；
- 右侧入口激活时变绿（`WorkspaceBridgeHandler.BuildStateSnapshot` → `computerUseActive` → `WorkspacePane` `.is-active` → `workspace.css`）。

## 3. 映射决策

### D1 对象 API 用「逻辑句柄」起步（P1）

不立刻引入原生 HWND 与 helper 通道；句柄落在现有能力上：

| dsh 概念 | P1 落法 |
|---|---|
| `appHandle` | 逻辑句柄，记录 `窗口标题 / 进程名 / monitor` |
| `windowId` | 逻辑句柄，同上（P3 换成 HWND） |
| `snapshotId` | 现有 `frame_id` |
| `getAccessibilityTree` | `IComputerUseAutomationHost.ObserveAsync` |
| `invoke/setValue/performAction` | `InteractAsync`（element_id 定向） |
| `click/scroll/drag/mouseMove` | `InteractAsync`（image 坐标或 element） |
| `getScreenshot` | `ObserveAsync` 的截图附件 |

理由：P1 必须能独立编译与验证；P3 才把底层换成子进程，届时只换实现、不换工具面。

### D2 工具面：`cua` 单工具 + `cua_get_api_reference`

```text
cua                : { method, params } —— 覆盖 CuaApi/CuaSurface/CuaWindow 全部方法
cua_get_api_reference : 返回方法清单与坐标规则（模型按需拉取，省 token）
```

`cua_run_code`（program 模式）放 P4，与 dsh 默认模式对齐时再切。

### D3 授权（P2）

`ApplicationGrantStore` 持久化 `executablePath → allow/deny`，首次询问复用现有审批卡；撤销入口放设置页 Computer Use 分区。工具级 `RequiresApproval` 保留为兜底。

### D4 执行体隔离（P3）

新增 `CuaWindows.Helper`（独立 exe），stdio JSON-RPC；`cua-windows/native` 是参考协议。CI 需新增打包步骤。

## 4. 落地顺序

| 阶段 | 内容 | 验收 |
|---|---|---|
| **P1** | 句柄表 + `cua` + `cua_get_api_reference`，移除三件套 | `dotnet build` 0 error；CU 轮次工具列表只剩新工具 |
| **P2** | 应用级持久授权 + 首用询问 + 撤销 | 同一 exe 第二次不再询问 |
| **P3** | helper 子进程 + 原生 HWND | 无 WPF 进程也能执行 UIA |
| **P4** | `cua_run_code` 程序模式 | 跨调用保留 app/window 对象 |
| **P5** | held inputs / 指针前钩子 / 动画高亮 / 窗口预览 | 取消时自动释放按键与鼠标 |

## 5. 验证约定

- 本机 `dotnet build Athlon.Agent.slnx -m:1 -nodeReuse:false`（并行节点会崩，见下）；
- 前端改动后 `npm run build` 并提交 `Assets/Chat` 产物；
- 失败用例必须区分「本次引入」与「既有红」：用 `git stash` 基线复跑对比。

## 6. P0/P1 已修项（相对 dsh 对齐缺陷）

| 项 | 修复 |
|---|---|
| 后台输入绑错窗 | `FrameState.TargetWindowHandle` = 观察时 `rootHandle`；post 不再用前景 HWND |
| `useSystemInput` 门禁与执行脱节 | `ComputerUseInteractRequest.ForceSystemInput` 贯通；结果回传 `level` / `background_input` |
| 无 helper 静默 SendInput | `SupportsBackgroundInput`；窗口目标且无 post 能力时拒绝而非冒充 Level 4 |
| observe 丢掉 hwnd | `ComputerUseObserveTarget.FromRequest` 贯通 `WindowHandle`；仅 hwnd 也走 WGC 窗捕获，不再退回光标显示器表层 BitBlt |
| `selectText`→`type_text` | `select_text` + TextPattern；`set_value`/`invoke` 真语义 |
| Schema 含未实现方法 | 移除 `launchApp`/`mouseMove`/`toggleMouse`/`paste`/`sendKeyEvent`；Capabilities 与 show/activate 一致 |
| 授权 | Approve/Deny 经 `IToolApprovalGate.OnApprovalDecisionAsync` 写入；Unknown 不再自动 Allowed；优先 `executablePath` |
| 取消释 held | `SessionTurnHost.Cancel` → `IComputerUseAutomationHost.Abort`（立刻取消 settle/drag + helper `abort` + 释 held）；turn 结束仍 `ReleaseInputsAsync` |
| Helper prepare | `CuaHelperUiObserver` 接高亮 + pointer gate |

**本轮不做（P2）：** 真 TS `cua_run_code`、macOS provider、独立 skill 文件、实现已从 schema 拿掉的 API。
