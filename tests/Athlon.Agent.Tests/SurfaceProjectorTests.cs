using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Tests;

public sealed class SurfaceProjectorTests
{
    [Fact]
    public void ProjectModelSurface_AppliesReplace_AndKeepsHumanTrackFull()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "later");
        var summary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nsum");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, a1),
            SessionEvent.MessageAppend(3, u2),
            SessionEvent.SurfaceReplace(
                4,
                summary,
                SurfaceOp.CreateReplace(1, 2),
                [1, 2],
                ["u1", "a1"])
        };

        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Equal(["s1", "u2"], model.Select(m => m.Id).ToArray());

        var human = SurfaceProjector.ProjectHumanTrack(events);
        Assert.Equal(["u1", "a1", "u2", "s1"], human.Select(m => m.Id).ToArray());
        Assert.True(SurfaceProjector.ModelSurfaceMatches(events, model));
    }

    [Fact]
    public void ProjectHumanTrack_UpdatesSameIdReplace_InPlace()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var running = ChatMessage.CreateWithId("tool:1", MessageRole.Tool, "running");
        var final = ChatMessage.CreateWithId("tool:1", MessageRole.Tool, "done");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, running),
            SessionEvent.SurfaceReplace(
                3,
                final,
                SurfaceOp.CreateReplace(2, 2),
                [2],
                ["tool:1"])
        };

        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Equal(["u1", "tool:1"], model.Select(m => m.Id).ToArray());
        Assert.Equal("done", model[^1].Content);

        // Running → final must update the human-track row, not leave the placeholder.
        var human = SurfaceProjector.ProjectHumanTrack(events);
        Assert.Equal(["u1", "tool:1"], human.Select(m => m.Id).ToArray());
        Assert.Equal("done", human[^1].Content);
    }

    [Fact]
    public void ProjectModelSurface_DeleteTurn_RemovesUntilNextUser()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "keep");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "keep");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "gone");
        var a2 = ChatMessage.CreateWithId("a2", MessageRole.Assistant, "gone");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, a1),
            SessionEvent.MessageAppend(3, u2),
            SessionEvent.MessageAppend(4, a2),
            SessionEvent.SurfaceDeleteTurn(5, "u2")
        };

        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Equal(["u1", "a1"], model.Select(m => m.Id).ToArray());

        // User-initiated delete erases both tracks (unlike compaction replace).
        var human = SurfaceProjector.ProjectHumanTrack(events);
        Assert.Equal(["u1", "a1"], human.Select(m => m.Id).ToArray());
    }

    [Fact]
    public void ProjectModelSurface_SkipsCompactionAudit_Appends()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "hi");
        var audit = ChatMessage.CreateWithId("c1", MessageRole.Compaction, "audit");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "yo");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, audit),
            SessionEvent.MessageAppend(3, a1)
        };

        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Equal(["u1", "a1"], model.Select(m => m.Id).ToArray());

        var human = SurfaceProjector.ProjectHumanTrack(events);
        Assert.Equal(["u1", "c1", "a1"], human.Select(m => m.Id).ToArray());
    }

    [Fact]
    public void FindModelSurfaceSeq_ReturnsReplaceNode_AfterSingleNodeReplace()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "hi");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "full");
        var a1Trimmed = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "trim");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, a1),
            SessionEvent.SurfaceReplace(
                3,
                a1Trimmed,
                SurfaceOp.CreateReplace(2, 2),
                [2],
                ["a1"])
        };

        Assert.Equal(3, SurfaceProjector.FindModelSurfaceSeq(events, "a1"));
        Assert.Equal(1, SurfaceProjector.FindModelSurfaceSeq(events, "u1"));
        Assert.Null(SurfaceProjector.FindModelSurfaceSeq(events, "missing"));
    }

    [Fact]
    public void ModelSurfaceMatches_DetectsDrift_AfterReplace()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var summary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nsum");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, u1),
            SessionEvent.MessageAppend(2, a1),
            SessionEvent.SurfaceReplace(
                3,
                summary,
                SurfaceOp.CreateReplace(1, 2),
                [1, 2],
                ["u1", "a1"])
        };

        var projected = SurfaceProjector.ProjectModelSurface(events);
        Assert.True(SurfaceProjector.ModelSurfaceMatches(events, projected));
        Assert.False(SurfaceProjector.ModelSurfaceMatches(events, [u1, a1]));
        Assert.False(SurfaceProjector.ModelSurfaceMatches(events, [summary, u1]));
    }

    [Fact]
    public void Synthesize_ThenProject_MatchesMessages()
    {
        var messages = new[]
        {
            ChatMessage.CreateWithId("u1", MessageRole.User, "hi"),
            ChatMessage.CreateWithId("a1", MessageRole.Assistant, "yo")
        };
        var events = SessionEventSynthesizer.FromMessages(messages);
        Assert.True(SurfaceProjector.ModelSurfaceMatches(events, messages));
        Assert.Equal(
            messages.Select(m => m.Id),
            SurfaceProjector.ProjectHumanTrack(events).Select(m => m.Id));
    }

    [Fact]
    public void ProjectModelSurface_DuplicateAppendSameId_KeepsOneRow()
    {
        var first = ChatMessage.CreateWithId("9be543c2eee44810a896782e5fef5298", MessageRole.User, "first");
        var second = ChatMessage.CreateWithId("9be543c2eee44810a896782e5fef5298", MessageRole.User, "second");
        var reply = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "yo");

        var events = new List<SessionEvent>
        {
            SessionEvent.MessageAppend(1, first),
            SessionEvent.MessageAppend(2, reply),
            SessionEvent.MessageAppend(3, second)
        };

        var model = SurfaceProjector.ProjectModelSurface(events);
        Assert.Equal(["9be543c2eee44810a896782e5fef5298", "a1"], model.Select(m => m.Id).ToArray());
        Assert.Equal("second", model[0].Content);
        Assert.Equal(1, SurfaceProjector.FindModelSurfaceSeq(events, first.Id));

        var human = SurfaceProjector.ProjectHumanTrack(events);
        Assert.Equal(["9be543c2eee44810a896782e5fef5298", "a1"], human.Select(m => m.Id).ToArray());
        Assert.Equal("second", human[0].Content);
    }

    [Fact]
    public void Synthesize_SkipsDuplicateMessageIds()
    {
        var first = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var dup = ChatMessage.CreateWithId("u1", MessageRole.User, "later");
        var events = SessionEventSynthesizer.FromMessages([first, dup]);
        Assert.Single(events);
        Assert.Equal("later", events[0].Message!.Content);
    }
}
