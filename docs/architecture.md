# Athlon desktop architecture

Source of truth for how the Windows desktop agent is layered today.
For AI edit rules, see [`AGENTS.md`](../AGENTS.md).
For session-switch caching, see [`session-switch-architecture.md`](session-switch-architecture.md).

## Layers

```
Athlon.Agent.Core            Domain contracts, AgentRuntime, tools policy (no WPF)
Athlon.Agent.Mcp / Skills    Small extension libraries → Core
Athlon.Agent.Infrastructure  LLM, storage, MCP runtime, Teams, Room HTTP/SSE, knowledge
Athlon.Agent.App             WPF chrome + WebView2 hosts + bridge + UI coordinators
web/athlon-chat              React shell (Vite → Assets/Chat/chat-app.js)
web/athlon-web / athlon-room Separate SPAs (static servers), not the desktop bridge
```

Dependency rule: **Core never references WPF**. Infrastructure does not reference App.
App implements Core host interfaces (Browser / Terminal / Computer Use) and replaces Null
implementations in DI.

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

- `MainShellViewModel` (~10 partials) is still a facade god-object; bridges take the concrete type.
- Dual protocol envelopes share one message pipe. Unknown timeline `type`s are **not** dropped
  silently: `WebChatView.DispatchPageMessage` traces `unknownPageMessage` via `ChatRenderTrace`
  plus `App.StartupTrace`, and `GetUnknownPageMessageStats()` exposes a running count and the most
  recent types for diagnostics. Contract tests in `WebChatViewPageMessageTests` guard constant
  uniqueness and host wiring. The remaining gap is that `WebBridgePageMessages` (C#) and the TS
  side have no compile-time sync — renaming a `type` still needs both sides edited by hand.

Refactor slices: see the Cursor canvas *Athlon 架构改造计划* (Wave 1+). New chat styles go in the
matching `src/styles/_*.css` feature file, not a second monolith.
