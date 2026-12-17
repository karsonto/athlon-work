# Agent / AI contributor guide

Short rules for Cursor, Copilot, and humans editing this repo with AI assistance.
Full architecture: [`docs/architecture.md`](docs/architecture.md).
Contributing: [`CONTRIBUTING.md`](CONTRIBUTING.md).

## Where to change what

| Intent | Primary location | Do not |
|--------|------------------|--------|
| Chat / composer / sidebar / settings / knowledge / teams UI | `web/athlon-chat/src/features/*` | Hand-edit `Assets/Chat/chat-app.js`; put static copies in `static-assets/` |
| Desktop bridge RPC | `src/Athlon.Agent.App/Services/Chat/*BridgeHandler.cs` + `BridgeHosts.cs` | Grow `MainShellViewModel` with new RPC logic; inject the topic `I*BridgeHost` |
| Bridge method names | `WebBridgeMethods.cs` **and** `web/athlon-chat/src/protocol/methods.ts` | Add string literals on one side only |
| Timeline replay / stream cards | `WebChatView*` + `IChatTimelineSurface` + `ChatEventSerializer*` + `features/timeline/` | Mix new timeline `type`s into RPC handlers; do not use workspace `ReactShellHost` for chat |
| Chat CSS | `web/athlon-chat/src/styles/_*.css` (entry `chat.css`) | Grow a second CSS monolith outside feature splits |
| Agent behavior / tools / prompts | `Athlon.Agent.Core` / `Infrastructure` | Put runtime policy in WPF ViewModels |
| Theme colors | `docs/development/theme-and-ui-conventions.md` + palettes | Scatter `#RRGGBB` in ViewModels |
| Session switch / caches | `MainShellViewModel.SessionSwitch.cs`, `SessionTurnUiController.*`, docs/session-switch-architecture.md | Re-create WebView per switch |

## Hard rules

1. **Minimal diffs** — no drive-by refactors in a feature PR ([CONTRIBUTING](CONTRIBUTING.md)).
2. **Do not enlarge known hot files** — prefer a focused module or narrow interface over another
   `MainShellViewModel.*.cs` method dump. Partials shrink files; they do **not** shrink the type.
3. **After React changes** — run `npm run build` in `web/athlon-chat` and commit updated
   `Assets/Chat/chat-app.*` (or let CI `tools/build-web.ps1` enforce it).
4. **Two SPAs stay separate** — do not merge `athlon-chat` / `athlon-web` / `athlon-room`.
   Share only host-free helpers under `web/shared`.
5. **Native HWND stays WPF** — Browser, Terminal, Computer Use overlays are not React targets.
6. **License / secrets** — never commit keys, `license.lic` for real accounts, or
   `~/.athlon-agent/credentials/`.

## Bridge checklist (new RPC)

1. Add the method constant to C# `WebBridgeMethods` and TS `protocol/methods.ts`.
2. Register on the **topic** handler (not a random handler).
3. Push state via `statePatch` for that topic; keep snapshots small and topic-scoped.
4. Prefer a narrow host interface over injecting `MainShellViewModel` (migration in progress).
5. Unknown timeline page `type`s must be registered in `WebBridgePageMessages` /
   `WebChatView.PageMessages` or removed — silent drop is a bug. Prefer
   `composer.questionSubmit` over legacy `planClarifySubmit`.

## Smoke after UI / bridge edits

Cold start (sidebar + chat visible) → send a message → switch session → open Settings save →
workspace Files open → light/dark theme. F5 must not reload the shell WebView.
