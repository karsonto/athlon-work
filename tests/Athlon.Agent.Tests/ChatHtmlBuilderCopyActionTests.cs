using System.IO;
using Athlon.Agent.App.Services;

namespace Athlon.Agent.Tests;

public sealed class ChatHtmlBuilderCopyActionTests
{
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
    public void BuildShellHtml_IncludesMessageCopyActionMarkupAndScript()
    {
        var surface = new ChatHtmlBuilder().BuildShellHtml()
            + "\n" + ReadChatAsset("chat-app.js")
            + "\n" + ReadChatAsset("chat-app.css");

        Assert.Contains("message-stack", surface);
        Assert.Contains("message-actions", surface);
        Assert.Contains("message-action-btn", surface);
        Assert.Contains("forkChat", surface);
        Assert.Contains("deleteChat", surface);
    }

    [Fact]
    public void BuildShellHtml_IncludesCopyI18nKeys()
    {
        var html = new ChatHtmlBuilder().BuildShellHtml();

        Assert.Contains("\"copy\"", html);
        Assert.Contains("\"copied\"", html);
        Assert.Contains("\"delete\"", html);
    }

    [Fact]
    public void BuildShellHtml_IncludesReadAloudButtonMarkupAndScript()
    {
        var surface = new ChatHtmlBuilder().BuildShellHtml()
            + "\n" + ReadChatAsset("chat-app.js")
            + "\n" + ReadChatAsset("chat-app.css");

        Assert.Contains("playAudio", surface);
        Assert.Contains("stopAudio", surface);
        Assert.Contains("applyChatTtsConfig", surface);
        Assert.Contains("message-action-btn.playing", surface);
    }

    [Fact]
    public void BuildShellHtml_IncludesReadAloudI18nKeys()
    {
        var html = new ChatHtmlBuilder().BuildShellHtml();

        Assert.Contains("\"play\"", html);
        Assert.Contains("\"stop\"", html);
        Assert.Contains("\"playing\"", html);
        Assert.Contains("\"ttsFailed\"", html);
    }

    [Fact]
    public void BuildTtsConfigScript_publishes_only_the_enabled_flag()
    {
        var script = ChatHtmlBuilder.BuildTtsConfigScript(true);

        Assert.Contains("\"enabled\":true", script);
        Assert.Contains("applyChatTtsConfig", script);
        Assert.DoesNotContain("endpoint", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("apiKey", script, StringComparison.OrdinalIgnoreCase);
    }
}
