using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class SessionMessageDeleteTests
{
    [Fact]
    public void TryRemoveUserTurn_RemovesUserAndFollowingUntilNextUser()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var tool = ChatMessage.CreateWithId("tool:c1", MessageRole.Tool, "ToolCallId: c1\nok");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "second");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "later");

        var kept = SessionMessageDelete.TryRemoveUserTurn([u1, a1, tool, u2, a2], "u1");

        Assert.NotNull(kept);
        Assert.Equal(["u2", "a2"], kept.Select(message => message.Id).ToArray());
    }

    [Fact]
    public void TryRemoveUserTurn_RemovesTrailingTurn()
    {
        var summary = ChatMessage.CreateWithId("s1", MessageRole.Summary, "summary");
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "keep");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "keep reply");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "delete me");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "gone");

        var kept = SessionMessageDelete.TryRemoveUserTurn([summary, u1, a1, u2, a2], "u2");

        Assert.NotNull(kept);
        Assert.Equal(["s1", "u1", "a1"], kept.Select(message => message.Id).ToArray());
    }

    [Fact]
    public void TryRemoveUserTurn_ReturnsNull_ForAssistantOrMissing()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "hello");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "hi");

        Assert.Null(SessionMessageDelete.TryRemoveUserTurn([u1, a1], "a1"));
        Assert.Null(SessionMessageDelete.TryRemoveUserTurn([u1, a1], "missing"));
        Assert.Null(SessionMessageDelete.TryRemoveUserTurn([u1], " "));
    }
}
