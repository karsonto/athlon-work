using System.IO;
using Athlon.Agent.App.Services;

namespace Athlon.Agent.Tests;

public sealed class MermaidFenceContractTests
{
    [Fact]
    public void MarkdownRenderer_emits_bare_pre_mermaid_for_mermaid_fence()
    {
        const string markdown = """
            ```mermaid
            flowchart LR
              A[mvn clean test] --> B[编译 main + test<br/>source/target 1.8]
            ```
            """;

        var html = MarkdownHtmlRenderer.ToHtmlFragment(markdown);

        Assert.Contains("<pre class=\"mermaid\">", html, StringComparison.Ordinal);
        Assert.Contains("&lt;br/>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("language-mermaid", html, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownRenderer_escapes_diagram_source_so_it_cannot_inject_markup()
    {
        const string markdown = """
            ```mermaid
            flowchart LR
              A[<img src=x onerror=alert(1)>] --> B[end]
            ```
            """;

        var html = MarkdownHtmlRenderer.ToHtmlFragment(markdown);

        Assert.Contains("<pre class=\"mermaid\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img", html, StringComparison.Ordinal);
    }

    [Fact]
    public void React_chat_bundle_includes_mermaid_lazy_renderer()
    {
        var bundle = ReadChatAsset("chat-app.js");

        Assert.Contains("mermaid-figure", bundle, StringComparison.Ordinal);
        Assert.Contains("mermaidBase", bundle, StringComparison.Ordinal);
    }

    private static string ReadChatAsset(string name)
    {
        var fromBase = Path.Combine(AppContext.BaseDirectory, "Assets", "Chat", name);
        if (File.Exists(fromBase))
            return File.ReadAllText(fromBase);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Athlon.Agent.App", "Assets", "Chat", name);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException($"Chat asset not found: {name}");
    }
}
