using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Tests;

public sealed class SessionSurfaceAccessTests
{
    [Fact]
    public async Task CommitMessage_Appends_AndProjectsMessages()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var user = ChatMessage.Create(MessageRole.User, "hi");

        session = await surface.CommitMessageAsync(session, user);

        Assert.Equal([user.Id], session.Messages.Select(m => m.Id).ToArray());
        var events = await store.LoadAsync(session.Id);
        Assert.True(SurfaceProjector.ModelSurfaceMatches(events, session.Messages));
    }

    [Fact]
    public async Task CommitMessage_SameId_ReplacesSingleNode()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var running = ChatMessage.CreateWithId("tool:1", MessageRole.Tool, "running");
        var final = ChatMessage.CreateWithId("tool:1", MessageRole.Tool, "done");

        session = await surface.CommitMessageAsync(session, running);
        session = await surface.CommitMessageAsync(session, final);

        Assert.Single(session.Messages);
        Assert.Equal("done", session.Messages[0].Content);
        var human = await surface.ResolveHumanAsync(session);
        Assert.Equal("done", human.Single(m => m.Id == "tool:1").Content);
    }

    [Fact]
    public async Task DuplicateAppend_DoesNotBreakModelResolve()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var first = ChatMessage.CreateWithId("9be543c2eee44810a896782e5fef5298", MessageRole.User, "first");
        var dup = ChatMessage.CreateWithId("9be543c2eee44810a896782e5fef5298", MessageRole.User, "dup");

        await store.AppendAsync(session.Id, SessionEvent.MessageAppend(1, first));
        await store.AppendAsync(session.Id, SessionEvent.MessageAppend(2, dup));

        session = await surface.SyncModelCacheAsync(session);
        var model = await surface.ResolveModelAsync(session);
        Assert.Single(model);
        Assert.Equal(first.Id, model[0].Id);
        Assert.Equal("dup", model[0].Content);
        _ = model.ToDictionary(message => message.Id, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ConcurrentCommit_SameNewId_WritesSingleSurfaceNode()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var message = ChatMessage.CreateWithId("m1", MessageRole.Assistant, "hello");

        await Task.WhenAll(
            surface.CommitMessageAsync(session, message),
            surface.CommitMessageAsync(session, message));

        var events = await store.LoadAsync(session.Id);
        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Single(model);
        Assert.Equal("m1", model[0].Id);
    }

    [Fact]
    public async Task CommitClear_EmptiesProjectionCache()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        session = await surface.CommitMessageAsync(session, ChatMessage.Create(MessageRole.User, "x"));
        Assert.NotEmpty(session.Messages);

        session = await surface.CommitClearAsync(session);
        Assert.Empty(session.Messages);
        Assert.Empty(await surface.ResolveHumanAsync(session));
    }

    [Fact]
    public async Task CommitDeleteTurn_RemovesFromBothTracks()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "keep");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "keep");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "gone");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "gone");
        session = await surface.CommitMessageAsync(session, u1);
        session = await surface.CommitMessageAsync(session, a1);
        session = await surface.CommitMessageAsync(session, u2);
        session = await surface.CommitMessageAsync(session, a2);

        session = await surface.CommitDeleteTurnAsync(session, "u2");
        Assert.Equal(["u1", "a1"], session.Messages.Select(m => m.Id).ToArray());
        Assert.Equal(["u1", "a1"], (await surface.ResolveHumanAsync(session)).Select(m => m.Id).ToArray());
    }

    [Fact]
    public async Task CompactionAudit_StaysOffModelSurface()
    {
        var store = new NullSessionEventStore();
        var surface = new SessionSurfaceAccess(store);
        var session = AgentSession.Create("t");
        var user = ChatMessage.Create(MessageRole.User, "hi");
        var audit = CompactionMessageContent.CreateCompactionMessage("audit body");
        session = await surface.CommitMessageAsync(session, user);
        session = await surface.CommitMessageAsync(session, audit);

        Assert.Equal([user.Id], session.Messages.Select(m => m.Id).ToArray());
        var human = await surface.ResolveHumanAsync(session);
        Assert.Contains(human, m => m.Id == audit.Id);
    }
}
