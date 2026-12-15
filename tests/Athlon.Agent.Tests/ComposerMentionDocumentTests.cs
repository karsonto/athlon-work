using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.Tests;

public sealed class ComposerMentionDocumentTests
{
    [Fact]
    public void ParseMentions_captures_at_relative_path_with_trailing_space()
    {
        var spans = ComposerMentionDocument.ParseMentions("see @src/Foo.cs more");

        var span = Assert.Single(spans);
        Assert.Equal("@src/Foo.cs ", span.InsertText);
        Assert.Equal("Foo.cs", span.DisplayName);
        Assert.Equal("src/Foo.cs", span.RelativePath);
        Assert.Equal(ComposerMentionKind.File, span.Kind);
        Assert.Equal(WorkspaceFileIconKind.CSharp, span.IconKind);
        Assert.Equal(4, span.Start);
    }

    [Fact]
    public void ParseMentions_captures_folder_with_trailing_slash()
    {
        var spans = ComposerMentionDocument.ParseMentions("@src/ ");

        var span = Assert.Single(spans);
        Assert.Equal("@src/ ", span.InsertText);
        Assert.Equal("src", span.DisplayName);
        Assert.Equal(ComposerMentionKind.File, span.Kind);
        Assert.Equal(WorkspaceFileIconKind.Folder, span.IconKind);
    }

    [Fact]
    public void ParseMentions_skips_excluded_active_query()
    {
        const string text = "see @rea";
        var spans = ComposerMentionDocument.ParseMentions(text, excludeStart: 4, excludeEnd: text.Length);

        Assert.Empty(spans);
    }

    [Fact]
    public void ParseMentions_captures_skill_token_with_trailing_space()
    {
        var spans = ComposerMentionDocument.ParseMentions("use //skill:demo ");

        var span = Assert.Single(spans);
        Assert.Equal(ComposerMentionKind.Skill, span.Kind);
        Assert.Equal("//skill:demo ", span.InsertText);
        Assert.Equal("demo", span.DisplayName);
        Assert.Equal("demo", span.RelativePath);
        Assert.Equal(4, span.Start);
    }

    [Fact]
    public void ParseMentions_captures_mcp_token()
    {
        var spans = ComposerMentionDocument.ParseMentions("use //mcp:demo-server here");

        var span = Assert.Single(spans);
        Assert.Equal(ComposerMentionKind.Mcp, span.Kind);
        Assert.Equal("//mcp:demo-server ", span.InsertText);
        Assert.Equal("demo-server", span.DisplayName);
        Assert.Equal(4, span.Start);
    }

    [Fact]
    public void ParseMentions_skips_excluded_skill_token()
    {
        const string text = "//skill:demo";
        var spans = ComposerMentionDocument.ParseMentions(text, excludeStart: 0, excludeEnd: text.Length);

        Assert.Empty(spans);
    }

    [Fact]
    public void ParseMentions_skips_slash_commands_and_emails()
    {
        Assert.Empty(ComposerMentionDocument.ParseMentions("/clear"));
        Assert.Empty(ComposerMentionDocument.ParseMentions("write user@example.com"));
        Assert.Empty(ComposerMentionDocument.ParseMentions("see//skill:embedded"));
    }

    [Fact]
    public void WorkspaceFileIconResolver_maps_cs_to_csharp()
    {
        var kind = WorkspaceFileIconResolver.Resolve("IConversationTranscriptWriter.cs", "src/IConversationTranscriptWriter.cs", isDirectory: false, isPlaceholder: false);
        Assert.Equal(WorkspaceFileIconKind.CSharp, kind);
    }
}
