# Session-switch architecture

How the desktop shell switches between chat sessions, what is cached, how the caches are
invalidated, which switches can roll the optimization back, and where the code lives.

Layer overview: [`architecture.md`](architecture.md). AI edit rules: [`../AGENTS.md`](../AGENTS.md).

## Goals

- Revisiting an already-rendered session should feel instant (target: p50 <= 100 ms / p95 <= 200 ms)
  without regressing a cold session's first paint.
- Switching must not flash, and per-session composer drafts and scroll position must survive.
- Streaming, turn folding, tool approval, plan cards and FILES_CHANGED behave exactly as before.
- The hot files stay small: new logic goes into focused modules, never back into the giants.

## Switch path

```
MainShellViewModel.SessionSwitch.cs     OpenSessionByIdAsync / LoadSessionInternalAsync
  -> PrepareSessionForSwitchAsync       save outgoing draft, persist
  -> TryPaintResidentSessionAsync       cached session + JS snapshot paint first
  -> LoadSnapshotAsync                  display page / disk reconcile after first paint
  -> LoadFullSessionAndAdoptAsync       hydrate the display window (paged)
  -> SwitchDisplayedSession             reuse the shell WebChatView (no re-create)
     -> WorkspacePane.BindDisplayedSession  swap session-scoped Terminal/Browser tab bag
  -> SessionTurnUiController.SyncChatView(immediate)   skipped when resident paint still matches
     -> SessionTurnUiController.Display.cs   HydrateDisplayAsync (vm rebuild)
     -> WebChatView.LoadMessagesAsync        replay shards -> WebView2
        -> timelineStore.handleCommand       React AG-UI / replay path
  -> ApplyLoadedSessionChrome           restore draft, clear attachments
```

`SessionSwitchProfiler` records each stage (`prepare`, `snapshotLoad`, `vmRebuild`, `replayBuild`,
`postBatches`, `jsRender`, `firstPaint`) and emits one structured `session.switch` event
(`IAppLogger` + `RuntimeDiagnostics`) carrying the session id, the hit kind
(`cold` / `replay` / `snapshot`) and the per-stage milliseconds. This is how the p50/p95 targets are
measured; no user-visible behaviour depends on it.

## Workspace pane bags (Terminal / Browser)

Right-side Workspace tabs are **session-scoped**, not a single app-global strip:

- `SessionWorkspacePaneBag` holds each session's `Tabs` / `ActiveTab` / browser·terminal serials.
- `SessionWorkspacePaneCache` is an LRU (default capacity `Ui.WorkspacePaneCacheCapacity` = 4).
  Displayed and running-turn (**pinned**) sessions are never evicted; eviction disposes Terminal
  ConPTYs in the dropped bag.
- `WorkspacePaneViewModel` remains a DI singleton **facade**: XAML still binds `WorkspacePane.Tabs`,
  while `BindDisplayedSession` swaps the underlying bag on chat session switch. Bag swaps suppress
  transient `ActiveTab=null` writes from the tab ListBox TwoWay binding and re-apply the bag's
  saved tab on `DispatcherPriority.Loaded` so Terminal/Browser content is not wiped on switch-back.
- `IWorkspacePaneResolver` lets automation hosts resolve the bag for the **run** `SessionId`
  (`IAgentRunContextAccessor`), not blindly the displayed session.
- **Terminal**: ConPTY (`ITerminalPtySession`) + WebView2/xterm stay alive per tab via
  `TerminalViewsHost` (inactive views sized to zero). Sessions remain in `TerminalSessionRegistry`
  so background turns can still `terminal_send_input` / read the ring buffer without the Terminal
  page being foreground.
- **Browser**: WebView2 stays alive per tab via `BrowserViewsHost` (inactive views sized to zero),
  including Browser tabs that belong to a cached but non-displayed session. Switching chat
  sessions or workspace tabs therefore keeps the current page instead of remounting and
  navigating again. Browser tools on a non-displayed session still fail fast with an explicit
  error (no silent cross-session writes).
- Files / Skills / Changes **content** is React (`WorkspacePane` in a second WebView,
  `contentOnly`). The tab strip and Browser/Terminal hosts remain WPF.

Delete / ephemeral discard paths call `WorkspacePane.RemoveSession` alongside `SessionRuntimeStore.Remove`.
Pin state is synced from `SyncSessionUiPin` together with `SessionUiCache.SetPinned`.

## Caching levels

Resolution order for a session turn:

1. **C# replay-shard cache** (implemented) - `ChatReplaySnapshotCache`
   - key: `sessionId` -> `{ revision, batches }`; LRU capacity 4, aligned with `SessionUiCache`.
   - `revision` is a content fingerprint (`ChatReplayRevision`, SHA-256 over message ids, roles,
     statuses, content, plan state, tool-call state and `CultureInfo.CurrentUICulture`).
   - On hit, `WebChatView` re-posts the already-serialized shards and skips
     `ChatEventSerializer.BuildReplayEvents` entirely.
2. **Markdown HTML memoization** (implemented) - `MarkdownHtmlRenderer.ToHtmlFragment`
   - content-hash LRU (256 entries, 32 KiB/entry) so even a cold session avoids re-rendering the
     same Markdown fragment twice.
3. **JS per-session timeline snapshot** (implemented) - `timelineStore` keeps up to 12 recently
   visited sessions. A revisit first posts `switchSession` without a revision so the page can
   paint the cached timeline immediately (Alma-style resident thread). Disk load and, if the
   page changed, authoritative replay run after that first paint.

## Invalidation matrix (conservative: unsure => miss)

| Event | Effect |
|---|---|
| Turn completes / streamed content changes | `revision` changes (content) -> miss |
| `Remove` / replace of a session's controller | `SessionUiCache.Remove` also drops the replay cache entry |
| Manual or automatic compaction | compaction card content + messages change -> miss |
| Session deleted | controller + replay cache entry dropped |
| Plan run added / removed / advanced | plan fields are part of `revision` -> miss |
| UI culture changes (i18n) | culture name is part of `revision` -> miss |
| Tool-call status / approval state changes | part of `revision` -> miss |
| `CacheReplayEvents` switch off | `TryGet` always misses; `Set` is discarded |

## Rollback switches (`UiSettings`)

| Switch | Default | Effect when `false` |
|---|---|---|
| `Ui.FastSessionSwitch` | `true` | Master switch: disables the C# replay cache end to end (old replay path). |
| `Ui.CacheReplayEvents` | `true` | Granular: disables only the C# replay-shard cache. |
| `Ui.PreserveSessionUiState` | `true` | Restores clear-composer-on-switch and scroll-to-bottom-on-switch. |

`ChatReplaySnapshotCache.Enabled` is initialised to `FastSessionSwitch && CacheReplayEvents`.
`SessionTurnUiController.PreserveSessionScroll` (fed from `PreserveSessionUiState`) decides whether
the replay command carries the session id that lets the JS restore a saved scroll position.

## Chat render protocol

`WebChatView` → React commands keep their existing shape; the switch work only adds a trailing
`sessionId` on the first replay shard and a `replayComplete` message carrying `renderMs`:

| Command / message | Notes |
|---|---|
| `replay` / replay shards | batched; first shard may carry `sessionId` (enables scroll restore) |
| `append` / `prepend` | incremental live updates / older-page prepend |
| `replayComplete` | `{ renderGeneration, renderMs }`; drives `jsRender` profiling |
| `historyAvailability` | tells the shell whether older pages exist |

Source of the React reducer: `web/athlon-chat/src/features/timeline/timelineStore.ts`.
Bundled output: `src/Athlon.Agent.App/Assets/Chat/chat-app.js` (do not hand-edit).

## Where the code lives

| Area | Location |
|---|---|
| Session switch orchestration | `ViewModels/MainShellViewModel.SessionSwitch.cs` (+ related partials) |
| Turn UI / hydrate / stream | `Services/SessionTurnUiController*.cs` |
| WebView host + postMessage | `Controls/WebChatView*.cs` |
| Replay serialization | `Services/Chat/ChatEventSerializer*.cs` |
| React timeline | `web/athlon-chat/src/features/timeline/` (`timelineStore`, cards) |
| Theme dictionaries | `Themes/Controls.*.xaml`, `Themes/ChatStyles.*.xaml` |

Prefer new logic in these focused modules. Do not grow `MainShellViewModel` / `SessionTurnUiController`
main files without extracting a narrow type or interface — see [`AGENTS.md`](../AGENTS.md).

## Verification

- `dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -c Release` - 0 errors.
- `dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj -c Release` - chat/replay,
  controller, theme and protocol-contract suites.
- After React timeline changes: `npm run build` in `web/athlon-chat`, then re-run desktop smoke
  (cold start, send, switch session).
