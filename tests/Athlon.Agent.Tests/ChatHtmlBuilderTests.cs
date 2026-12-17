using System.IO;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Themes;

namespace Athlon.Agent.Tests;

public sealed class ChatHtmlBuilderTests
{
    private readonly ChatHtmlBuilder _builder = new();
    private static readonly Lazy<string> AppJs = new(() => ReadChatAsset("chat-app.js"));
    private static readonly Lazy<string> AppCss = new(() => ReadChatAsset("chat-app.css"));

    public ChatHtmlBuilderTests()
    {
        AppCultureManager.SetCulture("zh-CN");
    }

    private string Surface(string? ssoDisplayName = null) =>
        _builder.BuildShellHtml(ssoDisplayName) + "\n" + AppJs.Value + "\n" + AppCss.Value;

    private static string ReadChatAsset(string fileName)
    {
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
    public void BuildShellHtml_mounts_react_chat_bundle_and_bootstrap_globals()
    {
        var html = _builder.BuildShellHtml();

        Assert.Contains("id=\"chat-root\"", html, StringComparison.Ordinal);
        Assert.Contains("chat-app.css", html, StringComparison.Ordinal);
        Assert.Contains("chat-app.js", html, StringComparison.Ordinal);
        Assert.Contains("window.__chatI18n=", html, StringComparison.Ordinal);
        Assert.Contains("window.__chatAssets=", html, StringComparison.Ordinal);
        Assert.Contains("window.__chatTts=", html, StringComparison.Ordinal);
        Assert.Contains("id=\"chat-theme-tokens\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"chat-code-syntax\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_exposes_theme_and_i18n_update_scripts()
    {
        var themeScript = _builder.BuildThemeUpdateScript();
        var i18nScript = _builder.BuildI18nUpdateScript();

        Assert.Contains("applyThemeUpdate(", themeScript, StringComparison.Ordinal);
        Assert.Contains("refreshMermaidTheme", themeScript, StringComparison.Ordinal);
        Assert.Contains("window.__chatI18n=", i18nScript, StringComparison.Ordinal);
        Assert.Contains("applyChatI18n", i18nScript, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildShellHtml_includes_localized_turn_activity_and_approval_keys()
    {
        var html = _builder.BuildShellHtml();

        Assert.Contains("\"workedFor\":", html, StringComparison.Ordinal);
        Assert.Contains("\"toolsUsedOne\":", html, StringComparison.Ordinal);
        Assert.Contains("\"toolsUsedMany\":", html, StringComparison.Ordinal);
        Assert.Contains("\"expandAll\":", html, StringComparison.Ordinal);
        Assert.Contains("\"collapseAll\":", html, StringComparison.Ordinal);
        Assert.Contains("\"approve\":", html, StringComparison.Ordinal);
        Assert.Contains("\"deny\":", html, StringComparison.Ordinal);
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(Strings.Get("Chat_WorkedFor")), html, StringComparison.Ordinal);
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(Strings.Get("Chat_ToolsUsedMany")), html, StringComparison.Ordinal);
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(Strings.Get("Chat_ExpandAll")), html, StringComparison.Ordinal);
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(Strings.Get("Chat_CollapseAll")), html, StringComparison.Ordinal);
    }

    [Fact]
    public void ChatBundle_contains_core_timeline_styles_and_protocol_contracts()
    {
        var surface = Surface();

        Assert.Contains("turn-activity-divider", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-toggle-all", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-cmd-card", surface, StringComparison.Ordinal);
        Assert.Contains("turn-activity-duration", surface, StringComparison.Ordinal);
        Assert.Contains("files-changed-card", surface, StringComparison.Ordinal);
        Assert.Contains("tool-approval", surface, StringComparison.Ordinal);
        Assert.Contains("image-lightbox", surface, StringComparison.Ordinal);
        Assert.Contains("ASSISTANT_STREAM_TEXT", surface, StringComparison.Ordinal);
        Assert.Contains("STATIC_ASSISTANT_HTML", surface, StringComparison.Ordinal);
        Assert.Contains("TURN_ACTIVITY", surface, StringComparison.Ordinal);
        Assert.Contains("FILES_CHANGED", surface, StringComparison.Ordinal);
        Assert.Contains("TOOL_APPROVAL_REQUEST", surface, StringComparison.Ordinal);
        Assert.Contains("PLAN_READY", surface, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildThemeUpdateScript_reflects_active_theme()
    {
        var previous = AppThemeManager.CurrentKind;
        try
        {
            AppThemeManager.Apply(AppThemeKind.Light);
            var lightScript = _builder.BuildThemeUpdateScript();
            Assert.Contains("vendor/github.min.css", lightScript, StringComparison.Ordinal);

            AppThemeManager.Apply(AppThemeKind.Dark);
            var darkScript = _builder.BuildThemeUpdateScript();
            Assert.Contains("vendor/github-dark.min.css", darkScript, StringComparison.Ordinal);
        }
        finally
        {
            AppThemeManager.Apply(previous);
        }
    }
}
