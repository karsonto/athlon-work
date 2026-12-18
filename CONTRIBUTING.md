# Contributing to Athlon Agent

Thank you for your interest in contributing! Athlon Agent is a native Windows AI coding agent built with .NET 10 and WPF. Every bug report, doc improvement, test, and pull request helps.

## Table of Contents

- [Code of Conduct](#code-of-conduct)
- [Ways to Contribute](#ways-to-contribute)
- [Development Setup](#development-setup)
- [Project Layout](#project-layout)
- [Architecture Rules](#architecture-rules)
- [Coding Conventions](#coding-conventions)
- [UI & Theme Changes](#ui--theme-changes)
- [Testing](#testing)
- [Commit Messages](#commit-messages)
- [Pull Request Process](#pull-request-process)
- [AI-Assisted Development](#ai-assisted-development)
- [Security & Secrets](#security--secrets)
- [License Note](#license-note)

---

## Code of Conduct

Be respectful and constructive. Focus on technical merit, keep discussions on-topic, and assume good intent. Harassment and personal attacks are not tolerated.

---

## Ways to Contribute

You do not need to write code to help:

| Type | Examples |
|------|----------|
| **Bug reports** | Crashes, theme glitches, tool failures — include steps to reproduce |
| **Feature ideas** | Open an issue first for large changes |
| **Code** | Bug fixes, tools, UI polish, tests |
| **Docs** | README, `docs/`, inline comments for non-obvious logic |
| **Screenshots** | Add images under `docs/images/` for the README (the folder does not exist yet — create it when you add the first image) |

**Good first issues** (from our roadmap):

- Tests for `AppPathProvider`, workspace guard, filesystem tools
- MCP server lifecycle (connect, `tools/list`, `tools/call`)
- Command execution confirmation UI
- Session branch management
- README screenshots and demo GIF

---

## Development Setup

### Requirements

- **Windows 10/11** (WPF target)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**

### Clone and run

```powershell
git clone https://github.com/karsonto/athlon-work.git
cd athlon-work

# Skip AD license gate in Debug (see License Note below)
$env:ATHLON_SKIP_LICENSE = "1"

dotnet run --project src/Athlon.Agent.App/Athlon.Agent.App.csproj
```

### Build and test

```powershell
dotnet build Athlon.Agent.slnx
dotnet test Athlon.Agent.slnx
```

### Bundled WebView2 Fixed Runtime

Release builds download and package a Fixed Version WebView2 Runtime for Windows 10 compatibility.

| File | Purpose |
|------|---------|
| `tools/webview2-runtime.version` | Pinned runtime version (must match a build on the [WebView2 download page](https://developer.microsoft.com/microsoft-edge/webview2/)) |
| `tools/webview2-runtime.download-url` | Pinned CAB CDN URL used when page scraping fails (update together with version) |
| `tools/fetch-webview2-fixed-runtime.ps1` | Downloads, expands, and copies runtime to `src/Athlon.Agent.App/runtimes/webview2/x64/` |

To refresh the bundled runtime locally or before a manual publish:

```powershell
pwsh tools/fetch-webview2-fixed-runtime.ps1
```

Release CI runs this script automatically before `dotnet publish`. At runtime, Windows 10 (build &lt; 22000) tries the bundled Fixed Version first; Windows 11 uses the same default WebView2 initialization as pre-v2.4.0 builds.

If you update `tools/webview2-runtime.version`, run the fetch script and verify chat rendering, Mermaid preview, and HTML preview on a machine without a separate WebView2 install.

If the app is running and locks output DLLs:

```powershell
dotnet build src/Athlon.Agent.App/Athlon.Agent.App.csproj -p:OutDir=.\artifacts\verify\out\
```

### Local data

Runtime files are stored under `%USERPROFILE%\.athlon-agent\` (settings, sessions, logs, credentials). Do not commit this folder or any API keys from it.

---

## Project Layout

```text
src/
  Athlon.Agent.App/             WPF UI, ViewModels, themes, scheduler
  Athlon.Agent.Cli/             Headless CLI host (Exe, → Core)
  Athlon.Agent.Core/            Agent runtime, settings, domain models
  Athlon.Agent.Infrastructure/  LLM client, tools, storage, licensing
  Athlon.Agent.Mcp/             MCP client foundation
  Athlon.Agent.Skills/          Skill loading and templates
  Athlon.Agent.SshPtyBridge/    SSH PTY helper process (Exe, → Infrastructure)
tests/
  Athlon.Agent.Tests/           xUnit tests
docs/
  adr/                          Architecture decision records (start at adr/README.md)
  development/                  Contributor guides (e.g. theme conventions)
  features/                     Feature deep-dives
  refactor/                     Refactor recipes + execution records (e.g. round-01-plan.md)
.github/workflows/              CI and release automation
```

### Where to put new code

| Change | Location |
|--------|----------|
| UI / windows / controls | `Athlon.Agent.App/` |
| ViewModels | `Athlon.Agent.App/ViewModels/` |
| Agent loop, prompts, settings models | `Athlon.Agent.Core/` |
| Tools, HTTP, file I/O, DPAPI | `Athlon.Agent.Infrastructure/` |
| MCP protocol | `Athlon.Agent.Mcp/` |
| Skill format / rendering | `Athlon.Agent.Skills/` |
| CLI commands / headless host | `Athlon.Agent.Cli/` |
| SSH PTY transport / helper process | `Athlon.Agent.SshPtyBridge/` |
| Unit tests | `tests/Athlon.Agent.Tests/` |

**Do not** put model-calling or tool logic in WPF code-behind or ViewModels beyond UI orchestration.

---

## Architecture Rules

1. **Extend the runtime, not the UI** — New agent behavior belongs in `AgentRuntime`, `AgentEnvironmentPromptBuilder`, and tool classes.
2. **MVVM** — Use `CommunityToolkit.Mvvm` patterns already in the project. Keep views thin.
3. **File-first persistence** — Use `IFileStorageService`, `IAppPathProvider`, and existing JSON/JSONL patterns. No database unless there is a strong product reason.
4. **Workspace safety** — File tools must respect `WorkspaceGuard`. Writes/edits go through `AtomicFile` with backups.
5. **No hardcoded paths** — Use `IAppPathProvider` (folder: `.athlon-agent` under the user profile). Do not use `%LocalAppData%` or `AthlonAgent` for default data paths.
6. **Minimal diffs** — Match surrounding style. Avoid drive-by refactors in the same PR as a feature fix.
7. **No giant files — executable gate.** Do not grow the known hot files, and do not add new ones.
   New session-switch/render logic goes into focused modules (`MainShellViewModel.SessionSwitch.cs`, `SessionTurnUiController.Display.cs`, `web/athlon-chat` timeline/composer features, the split theme dictionaries) — see [`docs/session-switch-architecture.md`](docs/session-switch-architecture.md) and [`docs/architecture.md`](docs/architecture.md). Prefer a **narrow interface or feature folder** over another `partial` dump onto `MainShellViewModel`. Partials shrink files; they do not shrink the type. AI editors: follow [`AGENTS.md`](AGENTS.md).

   **Whitelist (debt inventory, measured 2026-12-18).** These product files already exceed 800 lines.
   Listing them does not bless their size — it freezes them.

   | File | Lines |
   |------|------:|
   | `src/Athlon.Agent.Infrastructure/Teams/TeamTaskOrchestrator.cs` | 1624 |
   | `web/athlon-chat/src/features/timeline/timeline.css` | 1502 |
   | `src/Athlon.Agent.App/ViewModels/TeamsPageViewModel.cs` | 1415 |
   | `src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs` | 1272 |
   | `src/Athlon.Agent.App/Services/SessionTurnUiController.cs` | 1095 |
   | `src/Athlon.Agent.Infrastructure/Teams/TeamLeaderTools.cs` | 1067 |
   | `src/Athlon.Agent.App/ViewModels/KnowledgeViewModel.cs` | 973 |
   | `web/athlon-chat/src/features/timeline/timelineStore.ts` | 861 |
   | `src/Athlon.Agent.App/Services/TeamTraceHtml.cs` | 807 |

   **Machine-checkable rules**

   1. A whitelisted file **must not grow**: its line count after your change ≤ the number above.
      Net-negative diffs on these files are welcome; net-positive ones are not.
   2. If one of them needs new functionality, extract a **real type** first (not another
      `MainShellViewModel.*.cs` partial), then call it.
   3. **New** `.cs` / `.ts` / `.tsx` files ≤ 400 lines; an extraction target ≤ 400 lines.
   4. Any file **not** in the table that measures ≥ 800 lines: the same freeze applies, and add a
      row to the table in the same PR. This table is a census, not a permission list.

   How to check: the line count is the total shown by your editor / IDE gutter (agent tooling:
   `file_read`'s `total_lines`). Re-measure instead of trusting this table blindly — the numbers
   drift on every merge. The wider gate list (single change reason, one facade, forbidden
   cross-layer references) lives in `docs/refactor/round-01-plan.md` §9.

---

## Coding Conventions

- **C#** — Follow existing naming, nullable reference types, and `sealed`/`partial` patterns in the codebase.
- **XAML** — Prefer `DynamicResource Brush.*` for theme-aware colors. Shared styles live in `Themes/Controls*.xaml`, `Themes/ChatStyles*.xaml`, `Theme.xaml`, `Overlays.xaml`; `Controls.xaml` / `ChatStyles.xaml` are merge entry points for the per-family dictionaries, so add to the family file, not the entry point.
- **Comments** — Only for non-obvious business logic; code should be self-explanatory where possible.
- **Tests** — Add tests for real behavior (parsers, guards, compaction logic). Skip tests that only assert trivial getters.

---

## UI & Theme Changes

All color and theme logic must stay centralized. **Read before editing UI:**

📄 **[docs/development/theme-and-ui-conventions.md](docs/development/theme-and-ui-conventions.md)**

Quick rules:

- Define colors only in `DarkAppThemePalette` / `LightAppThemePalette` → `UiChromeColors` → `Brush.*` resources.
- Resolve brushes in code via `ThemeBrushResolver` or `ChatMessageToneColors` — never scatter `#RRGGBB` in ViewModels.
- Components that set `Foreground` / `Background` in code must handle `AppThemeManager.ThemeChanged` (or use `DynamicResource` in XAML).
- Markdown / FlowDocument: use `FlowDocumentMarkdownThemeFactory`; on theme switch, force document rebuild.
- Light and dark themes share **Indigo** (`#6366F1`) as the accent color.

After UI changes, manually verify **light ↔ dark** theme switching on chat messages (text, tables, code blocks, copy buttons).

---

## Testing

```powershell
# All tests
dotnet test tests/Athlon.Agent.Tests/Athlon.Agent.Tests.csproj

# Filtered (example)
dotnet test tests/Athlon.Agent.Tests --filter "FullyQualifiedName~FlowDocument"
```

CI (`.github/workflows/ci.yml`) runs **Debug and Release builds** on `windows-latest`. Run both locally when touching build-sensitive code (WPF, XAML, conditional compilation).

Before opening a PR:

- [ ] `dotnet build Athlon.Agent.slnx` succeeds
- [ ] `dotnet test Athlon.Agent.slnx` passes (if tests exist for your area)
- [ ] No new hardcoded secrets or license private keys
- [ ] UI changes checked in both themes (if applicable)

---

## Commit Messages

Use [Conventional Commits](https://www.conventionalcommits.org/) style, matching project history:

```text
feat: add scheduled task retry on failure
fix: resolve markdown table colors after theme switch
docs: update README quick start
refactor: extract FlowDocument theme factory
test: cover workspace guard path traversal
chore: bump Velopack tool version
```

- **feat** — new feature
- **fix** — bug fix
- **docs** — documentation only
- **refactor** — code change without behavior change
- **test** — tests only
- **chore** — tooling, build, misc

Write the subject in English, imperative mood, ≤ 72 characters when possible. Add a body for non-obvious context.

---

## Pull Request Process

1. **Fork** and create a branch from `main` (e.g. `fix/theme-table-colors`, `feat/mcp-connect`).
2. **Keep PRs focused** — one logical change per PR when possible.
3. **Describe** what changed and why. Include screenshots for UI changes (light + dark if relevant).
4. **Link issues** if applicable (`Fixes #123`).
5. **Ensure CI passes** — GitHub Actions must be green.
6. **Respond to review** — maintainers may request changes before merge.

### PR checklist (copy into description)

```markdown
## Summary
- ...

## Test plan
- [ ] Built locally (Debug + Release)
- [ ] Tests pass
- [ ] Manually tested: ...
- [ ] Theme switch verified (if UI)
```

---

## AI-Assisted Development

AI tools (Cursor, Copilot, etc.) are welcome if you review the output carefully.

Guidelines:

- Start with **[`AGENTS.md`](AGENTS.md)** and **[`docs/architecture.md`](docs/architecture.md)** for where to edit.
- Point AI at **[theme-and-ui-conventions.md](docs/development/theme-and-ui-conventions.md)** before UI work.
- Bridge RPC names must be added to both `WebBridgeMethods.cs` and `web/athlon-chat/src/protocol/methods.ts`.
- Do not commit unreviewed bulk refactors or unrelated file changes.
- Verify build and behavior yourself — AI may miss WPF theme edge cases.
- For `.pen` design files, use Pencil MCP tools only (do not edit `.pen` as plain text).
- Prefer extending existing abstractions (`AgentRuntime`, `ThemeBrushResolver`, tools) over duplicating logic.

---

## Security & Secrets

**Never commit:**

- API keys, tokens, or passwords
- `tools/license/keys/private.pem` or generated `license.lic` for real accounts
- Contents of `~/.athlon-agent/credentials/`
- Customer data or session exports

Report security issues privately to the maintainers rather than opening a public issue, if the issue is sensitive.

---

## License Note

Source is open for learning and contribution. **Production deployments** may require an AD-bound license file (see [tools/license/README.md](tools/license/README.md)).

For local development:

```powershell
$env:ATHLON_SKIP_LICENSE = "1"   # Debug builds only
```

By contributing, you agree that your contributions are licensed under the same terms the project maintainers apply to the codebase. If you are unsure about licensing for your employer, check with your legal team before contributing.

---

## Questions?

- Open a [GitHub Issue](https://github.com/karsonto/athlon-work/issues) for bugs and feature discussion.
- Read the [README](README.md) for architecture overview and configuration.

Thank you for helping make Athlon Agent better!
