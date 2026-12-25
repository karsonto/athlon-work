using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class SessionTurnRewriteTests
{
    [Fact]
    public void FindOwningUserMessage_WalksBackFromAssistant()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "second");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "later");

        var owner = SessionTurnRewrite.FindOwningUserMessage([u1, a1, u2, a2], "a2");

        Assert.NotNull(owner);
        Assert.Equal("u2", owner.Id);
    }

    [Fact]
    public void UserIdsFrom_IncludesTargetAndLaterUsers()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "second");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "later");
        var u3 = ChatMessage.CreateWithId("u3", MessageRole.User, "third");

        var ids = SessionTurnRewrite.UserIdsFrom([u1, a1, u2, a2, u3], "u2");

        Assert.Equal(["u2", "u3"], ids);
    }
}
