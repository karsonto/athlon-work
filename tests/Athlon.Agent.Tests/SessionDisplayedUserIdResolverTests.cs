using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class SessionDisplayedUserIdResolverTests
{
    [Fact]
    public void Resolve_KeepsDurableId()
    {
        var user = ChatMessage.CreateWithId("durable-user", MessageRole.User, "hello");
        var displayed = new[]
        {
            new DisplayedTimelineMessage(user.Id, MessageRole.User, user.Content)
        };

        var resolved = SessionDisplayedUserIdResolver.Resolve(user.Id, displayed, [user]);

        Assert.Equal(user.Id, resolved);
    }

    [Fact]
    public void Resolve_MapsLiveUserBubbleToTranscriptId()
    {
        var durable = ChatMessage.CreateWithId("durable-user", MessageRole.User, "你是？");
        var assistant = ChatMessage.CreateWithId("asst-1", MessageRole.Assistant, "我是助手");
        var displayed = new[]
        {
            new DisplayedTimelineMessage("ui-user", MessageRole.User, "你是？"),
            new DisplayedTimelineMessage(assistant.Id, MessageRole.Assistant, assistant.Content)
        };

        var resolved = SessionDisplayedUserIdResolver.Resolve("ui-user", displayed, [durable, assistant]);

        Assert.Equal(durable.Id, resolved);
    }

    [Fact]
    public void Resolve_MapsEachLiveTurnIndependently()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply-1");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "second");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "reply-2");
        var displayed = new[]
        {
            new DisplayedTimelineMessage("live-1", MessageRole.User, "first"),
            new DisplayedTimelineMessage(a1.Id, MessageRole.Assistant, a1.Content),
            new DisplayedTimelineMessage("live-2", MessageRole.User, "second"),
            new DisplayedTimelineMessage(a2.Id, MessageRole.Assistant, a2.Content)
        };

        Assert.Equal("u1", SessionDisplayedUserIdResolver.Resolve("live-1", displayed, [u1, a1, u2, a2]));
        Assert.Equal("u2", SessionDisplayedUserIdResolver.Resolve("live-2", displayed, [u1, a1, u2, a2]));
        Assert.Equal("a2", SessionDisplayedUserIdResolver.Resolve("a2", displayed, [u1, a1, u2, a2]));
    }

    [Fact]
    public void Resolve_MapsLiveTailAfterHydratedHistory()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "old");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "old-reply");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "new");
        var displayed = new[]
        {
            new DisplayedTimelineMessage(u1.Id, MessageRole.User, u1.Content),
            new DisplayedTimelineMessage(a1.Id, MessageRole.Assistant, a1.Content),
            new DisplayedTimelineMessage("live-new", MessageRole.User, "new")
        };

        var resolved = SessionDisplayedUserIdResolver.Resolve("live-new", displayed, [u1, a1, u2]);

        Assert.Equal(u2.Id, resolved);
    }
}
