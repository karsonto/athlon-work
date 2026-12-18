# Athlon desktop architecture

Source of truth for how the Windows desktop agent is layered today.
For AI edit rules, see [`AGENTS.md`](../AGENTS.md).
For session-switch caching, see [`session-switch-architecture.md`](session-switch-architecture.md).

## Layers

```
Athlon.Agent.Core            Domain contracts, AgentRuntime, tools policy (no WPF)
Athlon.Agent.Mcp / Skills    Small extension libraries → Core
Athlon.Agent.Infrastructure  LLM, storage, MCP runtime, Teams, Room HTTP/SSE, knowledge
Athlon.Agent.Cli             Headless CLI host (Exe) → Core
Athlon.Agent.SshPtyBridge    SSH PTY helper process (Exe) → Infrastructure
Athlon.Agent.App             WPF chrome + WebView2 hosts + bridge + UI coordinators
web/athlon-chat              React shell (Vite → Assets/Chat/chat-app.js)
web/athlon-web / athlon-room Separate SPAs (static servers), not the desktop bridge
```

Dependency rule: **Core never references WPF**. Infrastructure does not reference App.
App implements Core host interfaces (Browser / Terminal / Computer Use) and replaces Null
implementations in DI.

Project references (from the `*.csproj` files, not aspiration):
`App` → `Core`, `Infrastructure`, `Skills`, `Mcp` (+ `Cli` / `SshPtyBridge` with
`ReferenceOutputAssembly=false`, build-order only); `Infrastructure` → `Core`, `Mcp`, `Skills`;
`Cli` → `Core`; `SshPtyBridge` → `Infrastructure`; `Core` → nothing.
This graph is acyclic and **round-01 did not change it** — no rule below was weakened.

## Desktop UI surfaces

| Surface | Owner | Notes |
|--------|--------|--------|
| Window chrome, column widths, toast, shutdown | WPF `MainWindow` | Borderless + `WindowChrome` |
| Nav, chat timeline, composer, settings, knowledge, skill hub, teams, CodeMirror editor | React `ShellApp` | `UnifiedShellWebView`, `__chatView = "shell"` |
| Workspace Files / Skills / Changes content | React `WorkspacePane` (`contentOnly`) | Second WebView, `__chatView = "workspace"` |
| Workspace tab strip, Browser, Terminal | WPF | ConPTY / browser HWND stay native |
| Computer Use overlay, SSH wizard, Team Trace, Mermaid/HTML preview | WPF windows | Not in the React shell |

There is **no** `PageViewFactory` and **no** `*PageView.xaml` for Chat/Settings/Knowledge.
Hosted React pages are listed in `Navigation/ReactHostedPages.cs`.

## Two WebViews, one bundle

Source: `web/athlon-chat`. Vite `outDir` is `src/Athlon.Agent.App/Assets/Chat` (`emptyOutDir: true`).
Build emits `chat-app.js` / `chat-app.css` and copies `web/athlon-chat/static-assets/` (app icon,
`vendor/` highlight themes). Changing React **requires** `npm run build` in `web/athlon-chat`
before the desktop app sees it; CI runs `tools/build-web.ps1`.

Do not hand-edit the committed `chat-app.js` bundle. Do not put hand-managed files only under
`Assets/Chat` — put them in `static-assets/` so the next build keeps them.

### React source layout

| Path | Role |
|------|------|
| `src/features/{timeline,composer,shell,workspace,editor,settings,knowledge,skillhub,teams,capture}/` | UI + stores by surface |
| `src/protocol/` | Bridge RPC helpers + `methods.ts` |
| `src/styles/chat.css` | Entry; `@import`s `_base.css` + per-feature CSS |
| `static-assets/` | Copied into `Assets/Chat` on build (not bundled by Rollup) |

## Bridge protocol

Shared dispatcher: `Services/Chat/WebBridgeProtocol.cs` (`WebBridgeDispatcher`).
Method name constants: `Services/Chat/WebBridgeMethods.cs` (C#) and
`web/athlon-chat/src/protocol/methods.ts` (TS).

### Envelope A — shell RPC

- Page → host: `{ type: "rpcRequest", id, method, params }`
- Host → page: `{ command: "rpcResponse", id, ok, result?, error? }`
- Host → page push: `{ command: "statePatch", topic, version, state }`
- Host → page event: `{ command: "hostEvent", event, payload? }`

Topics align with React stores: `composer`, `sidebar`, `workspace`, `layout`, `editor`,
`settings`, `knowledge`, `skillhub`, `teams`.

Handlers live under `Services/Chat/*BridgeHandler.cs`. Prefer **one topic → one handler**.
Handlers depend on narrow `I*BridgeHost` interfaces (see `BridgeHosts.cs`), not the concrete
`MainShellViewModel` type. State pushes go through `BridgeStatePusher`.
All `shell.*` RPC (layout, theme, sidebars, error banner, navigateChat, capture) register on
`ShellLayoutBridgeHandler`. Layout `statePatch` owns chrome flags (theme, sidebar tooltips,
workspace maximized); composer snapshots stay input/send focused.
Timeline page `type`s dispatch via `WebChatView` page-message registry
(`WebBridgePageMessages`); unknown types are traced, counted, and exposed via
`GetUnknownPageMessageStats()`. See [Known debt](#known-debt-do-not-enlarge) for the remaining gap.

### Envelope B — timeline (same WebMessage pipe)

- Host → page: `{ command: "replay" | "append" | "prepend" | "event" | … }`
- Page → host: `{ type: "copy" | "planBuild" | "toolApproval" | … }` (no RPC id)

Timeline traffic is handled in `WebChatView` + `ChatEventSerializer`, not by topic handlers.
Do not add new timeline `type` values without registering them in the host switch/registry.

## Session switch (summary)

`MainShellViewModel.SessionSwitch` → `SessionTurnUiController` → `WebChatView.LoadMessagesAsync`
→ React `timelineStore`. Caches: `SessionUiCache`, `ChatReplaySnapshotCache`,
`SessionWorkspacePaneCache`. Details: [`session-switch-architecture.md`](session-switch-architecture.md).

## What stays native (do not move to React)

- Browser WebView2 automation host
- Terminal ConPTY + xterm host
- Computer Use input / overlay
- Window maximize / work-area / custom chrome
- Native file/folder dialogs and WPF context menus still opened from some bridge methods

## Chat WebView surfaces

| Control | Interfaces | Role |
|---------|------------|------|
| `WebChatView` | `IReactShellHost` + `IChatTimelineSurface` | Main shell: bridge + timeline replay |
| `ReactShellHost` | `IReactShellHost` (`EnableTimeline=false`) | Workspace Files/Skills/Changes only |

Turn UI talks to `IChatTimelineSurface` (not the control type). Workspace must not run the replay pipeline.
Room LAN stack lives under `Athlon.Agent.Infrastructure.Room`; App only registers `RoomDesktopLauncher` for browser open.

## Known debt (do not enlarge)

- `MainShellViewModel` (body file `MainShellViewModel.cs` 1272 lines + **9**
  `MainShellViewModel.*.cs` partial files = 10 files total; the body file itself is **not** a
  partial) is still a facade god-object. The
  "bridges take the concrete type" part of this note is **stale**: topic handlers depend on the
  narrow `I*BridgeHost` surfaces declared in `Services/Chat/BridgeHosts.cs`, and after round-01
  (`docs/adr/0001-narrow-host-interface-for-code-block-copy-notice.md`)
  `Services/FlowDocumentCodeBlockEnhancer.cs` no longer casts the window
  `DataContext` to `ViewModels.MainShellViewModel` either. Remaining concrete-type edges in
  `Services/` are `MainWindowShutdownCoordinator.TryCloseAsync(Window, MainShellViewModel, CancelEventArgs)`
  plus comment-only mentions in `ComposerBridgeHandler.cs:21` / `SidebarBridgeHandler.cs:14`
  (XML-doc `<see cref>`) and `BridgeHosts.cs:12-13` / `SessionSwitchProfiler.cs:111`
  (XML-doc `<c>` / plain text) — comments only, no compile dependency.
  All of them use the unqualified `MainShellViewModel`; `grep -rn "ViewModels.MainShellViewModel"`
  over `src` returns 0, which is the literal that gate G4 in
  [`refactor/round-01-plan.md`](refactor/round-01-plan.md) §9 counts.
- Dual protocol envelopes share one message pipe. Unknown timeline `type`s are **not** dropped
  silently: `WebChatView.DispatchPageMessage` traces `unknownPageMessage` via `ChatRenderTrace`
  plus `App.StartupTrace`, and `GetUnknownPageMessageStats()` exposes a running count and the most
  recent types for diagnostics. Contract tests in `WebChatViewPageMessageTests` guard constant
  uniqueness and host wiring. The remaining gap is that `WebBridgePageMessages` (C#) and the TS
  side have no compile-time sync — renaming a `type` still needs both sides edited by hand.

Refactor slices: see the Cursor canvas *Athlon 架构改造计划* (Wave 1+). New chat styles go in the
matching `src/styles/_*.css` feature file, not a second monolith.

## Refactor guard rails

The debt above is paid down in numbered rounds. The recipes — target `file:line`, step-by-step
transforms, equivalence checkpoints, static gates, rollback — live in
[`refactor/round-01-plan.md`](refactor/round-01-plan.md).

- **Round 1 scope** — narrow-interface cut in `Services/FlowDocumentCodeBlockEnhancer.cs`, two
  extractions out of `ViewModels/MainShellViewModel.Chrome.cs` (pure scan vs. workspace read), plus
  guard-net tests before touching `SessionTurnUiController` / `TeamsPageViewModel` /
  `MainShellViewModel`.
- **Merge rules** — steps marked `🔒M1` there need a machine with the .NET 10 SDK; the rest may merge
  on static gates only and must carry `[static-verified]` in the commit message.
- **Read its §0 first** — that round's baseline was never compiled (no .NET toolchain on the authoring
  host), so the manual states the re-run triggers and quotes the CI commands verbatim.

A new `MainShellViewModel.*.cs` partial method dump is not an extraction: partials shrink files, not
the type (`AGENTS.md` hard rule 2). Every slice must land as a real type of at most 400 lines.

### Round-01 as executed (2026-12-18) — **static-verified, never compiled**

The authoring host has **no .NET toolchain** (`dotnet` / `msbuild` / VS absent), so nothing in this
round was built or tested. Equivalence is a **static argument** (grep + diff + line counts), not a
green CI run. Never read these entries as "build passes".

| Landed | Type | Where | Responsibility |
|--------|------|-------|----------------|
| R1 | `Services/ICodeBlockNoticeHost` (public, 11 lines) | declared in `Services/ICodeBlockNoticeHost.cs`; implemented by `MainShellViewModel` | The only host surface a code-block card needs: `ShowCopyNotice(string)`. Keeps the static enhancer off the concrete view-model type. |
| R2a | `Services/TeamTaskReplayScan` (internal static, 69 lines) | `Services/TeamTaskReplayScan.cs`; called from `MainShellViewModel.Chrome.cs` → `TryCollectTeamFilesForReview` | Pure parsing: strip the `files:` anchor, find the anchor index, collect Team task ids after it. No IO, no session state, no async. |
| R2b | `Services/WorkspaceDiffBackfill` | **does not exist** | 🔒 Blocked: workspace read + swallowing catches. Needs a .NET 10 SDK and tests first. See ADR 0002. |

Navigation for the next agent:

- **Changing the code-block copy notice / copy button** → `Services/FlowDocumentCodeBlockEnhancer.cs`
  (`BuildCard`) + `Services/ICodeBlockNoticeHost.cs`. Do not cast `DataContext` back to
  `MainShellViewModel`, and do not widen the interface (ADR 0001).
- **Changing team Review file replay** → `Services/TeamTaskReplayScan.cs` (pure rules) +
  `ViewModels/MainShellViewModel.Chrome.cs` (`OnReviewFilesRequested`, `TryCollectTeamFilesForReview`).
  Keep session state, `MergeByPath` and `RememberPublishedTurnFiles` in the view model (ADR 0002).
- **Unclaimed test edits (not round-01)** → two `tests/` files carry +196 uncommitted lines that no
  worker claims and that were never compiled or run; treat them as unverified input, not as coverage.
  Facts, the R1/R2a compatibility verdict and the keep/rollback commands: `refactor/round-01-plan.md` §18.
- **Rollback**: per-file `git checkout -- ...` steps are in `refactor/round-01-plan.md` §13 and in each ADR.

Decisions and rejected alternatives: [`adr/README.md`](adr/README.md) (ADR 0001 narrow interface,
ADR 0002 R2a/R2b split). Dependency rules above are unchanged by this round: `Services` still must
not take `ViewModels.MainShellViewModel`; the single remaining exception is named under
[Known debt](#known-debt-do-not-enlarge).
