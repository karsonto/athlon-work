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
