using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Infrastructure.SubAgents;

namespace Athlon.Agent.Tests;

public sealed class SubAgentCardTests
{
    [Fact]
    public void Title_prefers_message_and_role_badge_keeps_a_short_name()
    {
        Assert.Equal(
            "Find record frame drag bug",
            SubAgentCardText.TitleFrom("Find record frame drag bug", "frame-bug", "Explorer"));
        Assert.Equal("Explorer", SubAgentCardText.RoleBadge("Explorer: search the recording UI", null));
        Assert.False(SubAgentCardText.ShouldDisplayCard("subagent", "action = list"));
        Assert.True(SubAgentCardText.ShouldDisplayCard(
            "subagent",
            "action = spawn\nrole = Explorer\nmessage = Find record frame drag bug"));
        Assert.False(SubAgentCardText.ShouldDisplayCard("subagent", "action = spawn"));
    }

    [Fact]
    public void Observe_tracks_the_latest_child_tool_and_explored_files()
    {
        var sink = new RecordingCardSink();
        var session = new SubAgentCardSession(
            sink,
            new SubAgentRunControl(),
            "call-1",
            "parent",
            "Find record frame drag bug",
            "Explorer");

        session.Observe(new AgentStreamEvent.ToolCallStart("c1", "grep_files", 0));
        session.Observe(new AgentStreamEvent.ToolCallArgs("c1", """{"pattern":"recording frame UI"}"""));
        session.Observe(new AgentStreamEvent.ToolCallStart("c2", "file_read", 0));
        session.Observe(new AgentStreamEvent.ToolCallArgs("c2", """{"path":"a.ts"}"""));
        session.Observe(new AgentStreamEvent.ToolCallEnd("c2"));
        session.Observe(new AgentStreamEvent.ToolCallStart("c3", "file_read", 0));
        session.Observe(new AgentStreamEvent.ToolCallArgs("c3", """{"path":"b.ts"}"""));

        Assert.Contains(sink.Updates, update => update.ActivityVerb == SubAgentActivityVerbs.Searching);
        var last = sink.Updates[^1];
        Assert.Equal(SubAgentActivityVerbs.Reading, last.ActivityVerb);
        Assert.Equal("b.ts", last.ActivityDetail);
        Assert.Equal(2, last.ExploredFileCount);
        Assert.Equal(SubAgentCardPhases.Running, last.Phase);
    }

    [Fact]
    public void Stop_ignores_later_child_events_and_seal_is_once()
    {
        var sink = new RecordingCardSink();
        var runs = new SubAgentRunControl();
        var session = new SubAgentCardSession(sink, runs, "call-1", "parent", "Find the bug", "Explorer");
        var linked = runs.Link("call-1", CancellationToken.None);
        Assert.True(runs.TryCancel("call-1"));
        Assert.True(linked.IsCancellationRequested);

        var before = sink.Updates.Count;
        session.Observe(new AgentStreamEvent.ToolCallStart("c9", "file_read", 0));
        Assert.Equal(before, sink.Updates.Count);

        session.Seal(SubAgentCardPhases.Cancelled);
        var sealedCount = sink.Updates.Count;
        session.Seal(SubAgentCardPhases.Failed);
        Assert.Equal(sealedCount, sink.Updates.Count);
        Assert.Equal(SubAgentCardPhases.Cancelled, sink.Updates[^1].Phase);
    }

    [Fact]
    public void Activity_summary_nests_a_spawn_subagent_and_keeps_list()
    {
        var summary = TurnActivitySummaryBuilder.Build(
        [
            Tool("c2", "file_read", "path = a.ts", "Read a.ts"),
            Tool("sub1", "subagent", "action = spawn; role = Explorer; message = Find record frame drag bug", "done"),
            Tool("sub2", "subagent", "action = list", "2 sessions")
        ]);

        Assert.NotNull(summary);
        Assert.Contains(summary!.Items, item => item.Kind == TurnActivityKind.Read);
        var spawn = Assert.Single(summary.Items, item => item.ToolCallId == "sub1");
        Assert.Equal(TurnActivityKind.Subagent, spawn.Kind);
        Assert.Equal("Find record frame drag bug", spawn.Detail);
        Assert.Equal("Explorer", spawn.Verb);
        var list = Assert.Single(summary.Items, item => item.ToolCallId == "sub2");
        Assert.Equal(TurnActivityKind.Tool, list.Kind);
    }

    [Fact]
    public void Replay_emits_a_sealed_subagent_card()
    {
        var user = new ChatMessageViewModel(ChatMessage.Create(MessageRole.User, "look at the drag bug"));
        var tool = Tool(
            "sub1",
            "subagent",
            "action = spawn; role = Explorer; message = Find record frame drag bug",
            "done");
        var events = ChatEventSerializer.BuildReplayEvents([user, tool], showToolCalls: false);

        Assert.Contains(
            events,
            json => json.Contains("SUBAGENT_CARD", StringComparison.Ordinal)
                && json.Contains("Find record frame drag bug", StringComparison.Ordinal)
                && json.Contains("Explorer", StringComparison.Ordinal));
    }

    private static ChatMessageViewModel Tool(string toolCallId, string toolName, string arguments, string summary) =>
        new(ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: " + toolCallId,
                $"Tool `{toolName}` succeeded.",
                "",
                "Arguments: " + arguments,
                "Summary: " + summary,
                "")));

    private sealed class RecordingCardSink : ISubAgentCardSink
    {
        public List<SubAgentCardUpdate> Updates { get; } = [];

        public void Publish(SubAgentCardUpdate update) => Updates.Add(update);
    }
}
