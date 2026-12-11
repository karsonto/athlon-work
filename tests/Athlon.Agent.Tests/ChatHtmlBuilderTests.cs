using System.IO;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Themes;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class ChatHtmlBuilderTests
{
    private readonly ChatHtmlBuilder _builder = new();
    private static readonly string[] TimelineModules =
    [
        "timeline-state.js",
        "timeline-render.js",
        "timeline-cards.js",
        "timeline-protocol.js"
    ];

    private static readonly Lazy<string> TimelineJs = new(() => ReadChatAsset("chat-timeline.js"));
    private static readonly Lazy<string> ShellCss = new(() => ReadChatAsset("chat-shell.css"));

    public ChatHtmlBuilderTests()
    {
        AppCultureManager.SetCulture("zh-CN");
    }

    private string Surface(string? ssoDisplayName = null) =>
        _builder.BuildShellHtml(ssoDisplayName) + "\n" + TimelineJs.Value + "\n" + ShellCss.Value;

    private static string ReadChatAsset(string fileName)
    {
        // The timeline script was split into focused modules; tests keep reading it as one source.
        if (string.Equals(fileName, "chat-timeline.js", StringComparison.Ordinal))
        {
            var combined = new System.Text.StringBuilder();
            foreach (var module in TimelineModules)
            {
                combined.Append(ReadChatAsset(module));
            }

            return combined.ToString();
        }

        var fromBase = Path.Combine(AppContext.BaseDirectory, "Assets", "Chat", fileName);
        if (File.Exists(fromBase))
            return File.ReadAllText(fromBase);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Athlon.Agent.App", "Assets", "Chat", fileName);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException($"Chat asset not found: {fileName}");
    }

    [Fact]
    public void BuildShellHtml_without_sso_user_shows_default_welcome_title()
    {
        var surface = Surface();

        Assert.Contains("id=\"chat-scroll\"", surface, StringComparison.Ordinal);
        Assert.Contains("id=\"empty-state\"", surface, StringComparison.Ordinal);
        Assert.Contains("chat-shell.css", surface, StringComparison.Ordinal);
        Assert.Contains("timeline-protocol.js", surface, StringComparison.Ordinal);
        Assert.Contains("updateEmptyStateVisibility", surface, StringComparison.Ordinal);
        Assert.Contains("scroller.scrollTop", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("avatar-user", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("Athlon 助手", surface, StringComparison.Ordinal);
        Assert.DoesNotContain(">您<", surface, StringComparison.Ordinal);
        // Welcome copy is rendered by the WPF centered composer hero.
        Assert.DoesNotContain("empty-state-title", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("empty-state-description", surface, StringComparison.Ordinal);
        var welcome = Strings.Get("Chat_WelcomeDescription");
        var welcomeProbe = welcome.Length <= 20 ? welcome : welcome[..20];
        Assert.DoesNotContain(welcomeProbe, surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_uses_dark_highlight_stylesheet_by_default()
    {
        AppThemeManager.Apply(AppThemeKind.Dark);

        var html = _builder.BuildShellHtml();

        Assert.Contains("github-dark.min.css", html, StringComparison.Ordinal);
        Assert.DoesNotContain("github.min.css", html, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_uses_light_highlight_stylesheet_in_light_theme()
    {
        AppThemeManager.Apply(AppThemeKind.Light);

        var html = _builder.BuildShellHtml();

        Assert.Contains("github.min.css", html, StringComparison.Ordinal);
        Assert.DoesNotContain("github-dark.min.css", html, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_with_sso_user_keeps_empty_state_hook_without_inline_welcome()
    {
        var html = _builder.BuildShellHtml("Zhang San");

        Assert.Contains("id=\"empty-state\"", html, StringComparison.Ordinal);
        // Personalized copy must not be inlined into empty-state HTML (hero owns welcome).
        Assert.DoesNotContain(Strings.Format("Chat_WelcomeTitleWithName", "Zhang San"), html, StringComparison.Ordinal);
        Assert.DoesNotContain("empty-state-title", html, StringComparison.Ordinal);
        Assert.DoesNotContain("empty-state-description", html, StringComparison.Ordinal);
        // i18n bootstrap still carries welcomeTitle templates for JS — that is expected.
        Assert.Contains("\"welcomeTitle\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_encodes_sso_display_name()
    {
        var html = _builder.BuildShellHtml("<script>alert(1)</script>");

        Assert.Contains("id=\"empty-state\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDocumentHtml_empty_messages_includes_replay_and_visibility_update()
    {
        var html = _builder.BuildDocumentHtml([], showToolCalls: false, ssoDisplayName: "Li Si");
        var surface = html + "\n" + TimelineJs.Value;

        Assert.Contains("id=\"empty-state\"", surface, StringComparison.Ordinal);
        Assert.DoesNotContain(Strings.Format("Chat_WelcomeTitleWithName", "Li Si"), surface, StringComparison.Ordinal);
        Assert.Contains("replayEvents", surface, StringComparison.Ordinal);
        Assert.Contains("updateEmptyStateVisibility", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_includes_theme_token_styles_and_applyThemeUpdate_helper()
    {
        var surface = Surface();

        Assert.Contains("id=\"chat-theme-tokens\"", surface, StringComparison.Ordinal);
        Assert.Contains("id=\"chat-code-syntax\"", surface, StringComparison.Ordinal);
        Assert.Contains("chat-shell.css", surface, StringComparison.Ordinal);
        Assert.Contains("--chat-bg:", surface, StringComparison.Ordinal);
        Assert.Contains("--file-chip-bg:", surface, StringComparison.Ordinal);
        Assert.Contains("--skill-chip-bg:", surface, StringComparison.Ordinal);
        Assert.Contains("--mcp-chip-bg:", surface, StringComparison.Ordinal);
        Assert.Contains("fillUserText", surface, StringComparison.Ordinal);
        Assert.Contains(".file-chip {", surface, StringComparison.Ordinal);
        Assert.Contains("createTypedMentionChip", surface, StringComparison.Ordinal);
        Assert.Contains("function applyThemeUpdate", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildThemeUpdateScript_updates_tokens_not_full_stylesheet()
    {
        AppThemeManager.Apply(AppThemeKind.Light);

        var script = _builder.BuildThemeUpdateScript();

        Assert.Contains("applyThemeUpdate(", script, StringComparison.Ordinal);
        Assert.Contains("github.min.css", script, StringComparison.Ordinal);
        Assert.DoesNotContain("github-dark.min.css", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_uses_reasoning_state_labels_without_legacy_text()
    {
        var surface = Surface();

        Assert.Contains("function t(key)", surface, StringComparison.Ordinal);
        Assert.Contains("applyChatI18n", surface, StringComparison.Ordinal);
        Assert.Contains("\"thinking\"", surface, StringComparison.Ordinal);
        Assert.Contains("\"thought\"", surface, StringComparison.Ordinal);
        Assert.Contains("window.__chatI18n", surface, StringComparison.Ordinal);
        Assert.Contains("trackReasoningDuration", surface, StringComparison.Ordinal);
        Assert.Contains("formatReasoningSeconds", surface, StringComparison.Ordinal);
        Assert.Contains("finalizeReasoningLabel", surface, StringComparison.Ordinal);
        Assert.Contains("updateReasoningThinkingLabel", surface, StringComparison.Ordinal);
        Assert.Contains("reasoningFinalizedMs", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("思维链", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_replayEvents_disables_reasoning_duration_tracking()
    {
        var surface = Surface();

        Assert.Contains("state.trackReasoningDuration = false", surface, StringComparison.Ordinal);
        Assert.Contains("state.trackReasoningDuration = true", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_receives_replay_commands_and_batches_dom_updates()
    {
        var surface = Surface();

        AssertContainsJs(surface, "window.chrome.webview.addEventListener('message'");
        AssertContainsJs(surface, "command.command === 'replay'");
        Assert.Contains("function beginBatch()", surface, StringComparison.Ordinal);
        Assert.Contains("function endBatch(forceScroll)", surface, StringComparison.Ordinal);
        Assert.Contains("html.replaying .message-row", surface, StringComparison.Ordinal);
        Assert.Contains("endBatch(true)", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_enables_atomic_replay_by_default()
    {
        var html = _builder.BuildShellHtml();
        Assert.Contains("\"atomicReplay\":\"1\"", html, StringComparison.Ordinal);

        var disabled = _builder.BuildShellHtml(atomicReplay: false);
        Assert.Contains("\"atomicReplay\":\"0\"", disabled, StringComparison.Ordinal);
    }

    [Fact]
    public void Timeline_css_includes_stream_line_blur_fade()
    {
        var css = ReadChatAsset("chat-shell.css");
        Assert.Contains("@keyframes streamLineReveal", css, StringComparison.Ordinal);
        Assert.Contains(".stream-line-enter", css, StringComparison.Ordinal);
        Assert.Contains("prefers-reduced-motion: reduce", css, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_uses_gated_coalesced_scrolling()
    {
        var surface = Surface();

        Assert.Contains("function isNearBottom()", surface, StringComparison.Ordinal);
        Assert.Contains("requestAnimationFrame", surface, StringComparison.Ordinal);
        Assert.Contains("state.autoScrollEnabled", surface, StringComparison.Ordinal);
        Assert.Contains("selectionchange", surface, StringComparison.Ordinal);
        Assert.Contains("hasActiveSelection()", surface, StringComparison.Ordinal);
        Assert.Contains("e.deltaY < 0", surface, StringComparison.Ordinal);
        Assert.Contains("requestToolDetail", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "command.command === 'toolDetail'");
        Assert.Contains("turn-activity-tool-detail", surface, StringComparison.Ordinal);
        Assert.Contains("endBatch(false)", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_lazily_highlights_new_code_blocks()
    {
        var surface = Surface();

        Assert.Contains("new IntersectionObserver", surface, StringComparison.Ordinal);
        Assert.Contains("codeObserver.observe(code)", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "if (pre.closest('.code-block')) return");
    }

    [Fact]
    public void BuildShellHtml_supports_html_code_block_preview()
    {
        var surface = Surface();

        Assert.Contains("\"preview\":", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "t('preview')");
        AssertContainsJs(surface, "langKey === 'html' || langKey === 'htm'");
        AssertContainsJs(surface, "post({ type: 'preview', html: raw })");
    }

    [Fact]
    public void BuildShellHtml_supports_loading_older_messages_with_scroll_anchor()
    {
        var surface = Surface();

        // Older history is loaded by scroll position, not by a sentinel element.
        Assert.Contains("function maybeLoadOlderOnScroll()", surface, StringComparison.Ordinal);
        Assert.Contains("state.hasOlderMessages", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "post({ type: 'loadOlder' })");
        AssertContainsJs(surface, "command.command === 'prepend'");
        Assert.Contains("function prependEvents(events, hasOlderMessages)", surface, StringComparison.Ordinal);
        // Older pages are shifted below the current minimum seq so they stay chronologically first.
        Assert.Contains("SEQ_PAGE_GAP", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_supports_inline_tool_approval_actions()
    {
        var surface = Surface();

        AssertContainsJs(surface, "case 'TOOL_APPROVAL_REQUEST':");
        AssertContainsJs(surface, "case 'TOOL_APPROVAL_RESOLVED':");
        AssertContainsJs(surface, "post({ type: 'toolApproval'");
        Assert.Contains("tool-approval-button approve", surface, StringComparison.Ordinal);
        Assert.Contains("ensureToolApprovalPanel", surface, StringComparison.Ordinal);
        Assert.Contains("awaiting_approval", surface, StringComparison.Ordinal);
        Assert.Contains(".tool-approval {", surface, StringComparison.Ordinal);
        Assert.Contains("border-radius: 12px;", surface, StringComparison.Ordinal);
        Assert.Contains("background: var(--panel);", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity", surface, StringComparison.Ordinal);
        Assert.Contains("scrollTurnActivityThoughts", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "case 'TURN_ACTIVITY':");
        Assert.Contains("formatWorkedFor", surface, StringComparison.Ordinal);
        Assert.Contains("syncTurnActivityChevron", surface, StringComparison.Ordinal);
        Assert.Contains("var keepOpen = !!(details && details.open && event.upsert === true);", surface, StringComparison.Ordinal);
        Assert.Contains("if (details.open) {", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("Live: open so the action list is visible while working.", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-duration", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-divider", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-toggle-all", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-cmd-card", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-line", surface, StringComparison.Ordinal);
        Assert.Contains("\"workedFor\":", surface, StringComparison.Ordinal);
        Assert.Contains("\"toolsUsedOne\":", surface, StringComparison.Ordinal);
        Assert.Contains("\"toolsUsedMany\":", surface, StringComparison.Ordinal);
        Assert.Contains("\"expandAll\":", surface, StringComparison.Ordinal);
        Assert.Contains("\"collapseAll\":", surface, StringComparison.Ordinal);
        AssertContainsLocalized(surface, Strings.Get("Chat_WorkedFor"));
        AssertContainsLocalized(surface, Strings.Get("Chat_ToolsUsedMany"));
        AssertContainsLocalized(surface, Strings.Get("Chat_ExpandAll"));
        AssertContainsLocalized(surface, Strings.Get("Chat_CollapseAll"));
        Assert.Contains("files-changed-card", surface, StringComparison.Ordinal);
        Assert.Contains("function filesChangedEntryKey", surface, StringComparison.Ordinal);
        Assert.Contains("function appendFilesChangedCard", surface, StringComparison.Ordinal);
        Assert.Contains("function appendTurnActivityCard", surface, StringComparison.Ordinal);
        Assert.Contains("filesChangedEntryKey(event)", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "case 'FILES_CHANGED':");
        Assert.Contains("user-image-thumb", surface, StringComparison.Ordinal);
        Assert.Contains("image-lightbox", surface, StringComparison.Ordinal);
        Assert.Contains("openImagePreview", surface, StringComparison.Ordinal);
        // Standalone reasoning bubbles are ignored; content folds into TURN_ACTIVITY.
        AssertContainsJs(surface, "case 'REASONING_MESSAGE_START':");
        AssertContainsJs(surface, "case 'REASONING_MESSAGE_CONTENT':");
        AssertContainsJs(surface, "case 'REASONING_MESSAGE_END':");
        Assert.Contains("\"approve\":", surface, StringComparison.Ordinal);
        Assert.Contains("\"deny\":", surface, StringComparison.Ordinal);
        AssertContainsLocalized(surface, Strings.Get("Chat_ToolApprovalApprove"));
        AssertContainsLocalized(surface, Strings.Get("Chat_ToolApprovalDeny"));
    }

    /// <summary>
    /// Timeline placement contract: every entry is keyed by a stable id and positioned strictly by
    /// <c>seq</c>, so a live card and its replayed twin resolve to the same slot instead of the old
    /// path-set/adoptable heuristics. The same seq policy exists in C# (TimelineOrderPolicy).
    /// </summary>
    [Fact]
    public void BuildShellHtml_places_timeline_entries_by_seq()
    {
        var timelineJs = ReadChatAsset("chat-timeline.js");

        Assert.Contains("function insertBySeq", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function registerEntry", timelineJs, StringComparison.Ordinal);
        Assert.Contains("seqForTurn(state.liveTurn", timelineJs, StringComparison.Ordinal);
        // The seq bands must mirror TimelineOrderPolicy.cs so live and replay agree. Activity folds
        // and content bubbles share one band: they are numbered together in transcript order.
        Assert.Contains("SEQ_TURN_BAND = 1000000", timelineJs, StringComparison.Ordinal);
        Assert.Contains("SEQ_CONTENT = 2000", timelineJs, StringComparison.Ordinal);
        Assert.Contains("SEQ_FILES = 800000", timelineJs, StringComparison.Ordinal);
    }

    /// <summary>
    /// Mermaid diagrams render inline: the timeline lazy-loads the bundled runtime, swaps the raw
    /// fenced block for an SVG figure, and degrades to the code block when rendering fails.
    /// </summary>
    [Fact]
    public void BuildShellHtml_renders_mermaid_diagrams_inline()
    {
        var timelineJs = ReadChatAsset("chat-timeline.js");
        var shellCss = ReadChatAsset("chat-shell.css");

        Assert.Contains("function ensureMermaidLoaded", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function renderMermaidBlocks", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function refreshMermaidTheme", timelineJs, StringComparison.Ordinal);
        Assert.Contains("window.__chatAssets", timelineJs, StringComparison.Ordinal);
        // Markdig emits <pre class="mermaid"> for a ```mermaid fence while the user-bubble path
        // builds <pre><code class="language-mermaid">, so the selector must cover both shapes.
        // Matching only the <code> form silently leaves every assistant diagram as raw text.
        Assert.Contains("'pre.mermaid, pre > code.language-mermaid'", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function mermaidSourceOf", timelineJs, StringComparison.Ordinal);
        Assert.Contains(".mermaid-figure", shellCss, StringComparison.Ordinal);
        Assert.Contains("pre.mermaid", shellCss, StringComparison.Ordinal);
    }

    /// <summary>
    /// A user paste can carry a ```mermaid fence too. Only the fence is special-cased (the rest
    /// stays literal text), mention offsets stay absolute, and replayed rows defer rendering to
    /// endBatch so the unattached node is not skipped.
    /// </summary>
    [Fact]
    public void BuildShellHtml_renders_mermaid_fences_in_user_bubbles()
    {
        var timelineJs = ReadChatAsset("chat-timeline.js");

        Assert.Contains("var USER_MERMAID_FENCE =", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function splitUserMermaidSegments", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function createUserMermaidBlock", timelineJs, StringComparison.Ordinal);
        Assert.Contains("function fillUserTextRange", timelineJs, StringComparison.Ordinal);
        Assert.Contains("code.textContent = source", timelineJs, StringComparison.Ordinal);
        Assert.Contains("state.pendingEnhancementRoots.push(text)", timelineJs, StringComparison.Ordinal);
        // No fence means the plain-text fast path, so split returns null and nothing changes.
        Assert.Contains("if (!match) return null;", timelineJs, StringComparison.Ordinal);
    }

    private static void AssertContainsLocalized(string html, string text)
    {
        var encoded = System.Text.Json.JsonSerializer.Serialize(text);
        Assert.True(
            html.Contains(text, StringComparison.Ordinal)
            || html.Contains(encoded.Trim('"'), StringComparison.Ordinal),
            $"Expected localized text '{text}' (or JSON-encoded form) in HTML.");
    }

    /// <summary>
    /// Bundle is esbuild IIFE output which normalizes string literals to double quotes.
    /// Accept either quote style so source and bundle both pass.
    /// </summary>
    private static void AssertContainsJs(string surface, string needle)
    {
        if (surface.Contains(needle, StringComparison.Ordinal))
        {
            return;
        }

        var alt = needle.Replace('\'', '"');
        Assert.True(
            surface.Contains(alt, StringComparison.Ordinal),
            $"Expected '{needle}' (or double-quoted form) in chat surface.");
    }

    [Fact]
    public void BuildShellHtml_does_not_parse_final_markdown_in_javascript()
    {
        var surface = Surface();

        Assert.DoesNotContain("marked.min.js", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("marked.parse", surface, StringComparison.Ordinal);
        Assert.DoesNotContain("finalizeAssistantMarkdown", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "case 'TEXT_MESSAGE_END':");
        Assert.Contains("resolveEventHtml(event)", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_applies_live_assistant_html_without_plain_text_append()
    {
        var surface = Surface();

        AssertContainsJs(surface, "case 'STATIC_ASSISTANT_HTML':");
        AssertContainsJs(surface, "case 'ASSISTANT_STREAM_TEXT':");
        Assert.Contains("event.streaming === true", surface, StringComparison.Ordinal);
        AssertContainsJs(surface, "applyAssistantStreamText(");
        AssertContainsJs(surface, "case 'TEXT_MESSAGE_CONTENT':");
        // Live text display comes from ASSISTANT_STREAM_TEXT; Markdown finalize via STATIC_ASSISTANT_HTML.
        Assert.DoesNotContain(
            "appendMessage('assistant'",
            surface,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "appendMessage(\"assistant\"",
            surface,
            StringComparison.Ordinal);
    }
}
