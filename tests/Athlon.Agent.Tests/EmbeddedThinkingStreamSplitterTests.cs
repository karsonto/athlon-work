using Athlon.Agent.Infrastructure.Chat;

namespace Athlon.Agent.Tests;

public sealed class EmbeddedThinkingStreamSplitterTests
{
    [Fact]
    public void Push_RoutesThinkBlockToReasoningAndAnswerToContent()
    {
        var splitter = new EmbeddedThinkingStreamSplitter();
        var content = new List<string>();
        var reasoning = new List<string>();

        splitter.Push("<think>", content.Add, reasoning.Add);
        splitter.Push("plan A", content.Add, reasoning.Add);
        splitter.Push("</think>\n", content.Add, reasoning.Add);
        splitter.Push("final", content.Add, reasoning.Add);
        splitter.Complete(content.Add, reasoning.Add);

        Assert.Equal("plan A", string.Concat(reasoning));
        Assert.Equal("\nfinal", string.Concat(content));
    }

    [Fact]
    public void Push_WithoutThinkTags_PassesThroughAsContent()
    {
        var splitter = new EmbeddedThinkingStreamSplitter();
        var content = new List<string>();
        var reasoning = new List<string>();

        splitter.Push("hello ", content.Add, reasoning.Add);
        splitter.Push("world", content.Add, reasoning.Add);
        splitter.Complete(content.Add, reasoning.Add);

        Assert.Empty(reasoning);
        Assert.Equal("hello world", string.Concat(content));
    }

    [Fact]
    public void Push_EndTagOnly_DoesNotPaintThinkingAsContent()
    {
        var splitter = new EmbeddedThinkingStreamSplitter();
        var content = new List<string>();
        var reasoning = new List<string>();

        // Same shape as the user screenshot: thought body + </think> + answer, no open tag.
        splitter.Push(
            "The user is asking who I am.</think>\n你好",
            content.Add,
            reasoning.Add);
        splitter.Complete(content.Add, reasoning.Add);

        Assert.Equal("The user is asking who I am.", string.Concat(reasoning));
        Assert.Equal("\n你好", string.Concat(content));
    }

    [Fact]
    public void Push_HoldsPartialStartTagAcrossChunks()
    {
        var splitter = new EmbeddedThinkingStreamSplitter();
        var content = new List<string>();
        var reasoning = new List<string>();

        splitter.Push("<thi", content.Add, reasoning.Add);
        Assert.Empty(content);
        Assert.Empty(reasoning);

        splitter.Push("nk>secret</think>ok", content.Add, reasoning.Add);
        splitter.Complete(content.Add, reasoning.Add);

        Assert.Equal("secret", string.Concat(reasoning));
        Assert.Equal("ok", string.Concat(content));
    }
}
