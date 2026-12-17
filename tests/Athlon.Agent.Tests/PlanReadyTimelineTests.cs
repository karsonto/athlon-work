using System.Text.Json;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Plan;

namespace Athlon.Agent.Tests;

/// <summary>
/// The plan-ready card is the one timeline entry that is not derived from the transcript:
/// <c>publish_plan</c> renders as a plan card, not a tool card, so a full replay used to drop it.
/// These tests pin the replacement contract: the projector reports the publishing turn, the replay
/// emits the card onto that turn's plan slot, and the card no longer sorts by arrival order.
/// </summary>
public sealed class PlanReadyTimelineTests
{
    private const string UserMessageId = "user-plan-1";

    [Fact]
    public void Publish_plan_is_not_projected_as_tool_or_activity()
    {
        var messages = TranscriptWithPlanPublish();

        var segments = ChatTimelineProjector.BuildSegments(messages, showToolCalls: true);

        var publishing = Assert.Single(segments, segment => segment.HasPlanPublish);
        Assert.Equal(UserMessageId, publishing.TurnAnchorId);
        // publish_plan must not appear as activity or as a content bubble: it renders as the plan
        // card the caller places on the turn's plan slot.
        Assert.DoesNotContain(
            publishing.Blocks.OfType<ChatTimelineProjector.ActivityBlock>().SelectMany(block => block.Messages),
            message => PlanTimelinePolicy.IsPublishPlanTool(message.ToolName));
        Assert.DoesNotContain(
            publishing.Blocks.OfType<ChatTimelineProjector.ContentBlock>().Select(block => block.Message),
            message => PlanTimelinePolicy.IsPublishPlanTool(message.ToolName));
        // The final reply survives as a content bubble.
        Assert.Contains(
            publishing.Blocks.OfType<ChatTimelineProjector.ContentBlock>().Select(block => block.Message),
            message => message.Content == "Plan is ready.");
    }

    [Fact]
    public void Publish_plan_turn_keeps_the_final_assistant_reply_as_a_bubble()
    {
        var messages = TranscriptWithPlanPublish();

        var projected = ChatTimelineProjector.BuildSegments(messages, showToolCalls: true);
        var publishing = Assert.Single(projected, segment => segment.HasPlanPublish);
        Assert.Contains(
            publishing.Blocks.OfType<ChatTimelineProjector.ContentBlock>().Select(block => block.Message),
            message => message.Content == "Plan is ready.");
    }

    [Fact]
    public void Replay_emits_the_plan_card_on_the_publishing_turn_slot()
    {
        var messages = TranscriptWithPlanPublish();
        var run = BuildRun();

        var events = ChatEventSerializer.BuildReplayEvents(
            messages,
            showToolCalls: true,
            planRun: run);

        var planReady = Assert.Single(events, json => json.Contains("PLAN_READY", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(planReady);
        var root = document.RootElement;

        Assert.Equal(run.Id, root.GetProperty("runId").GetString());
        // The projector numbers a user message and its response as consecutive bands, so the first
        // turn's publish response is band 1. The card lands on that band's plan slot, which is after
        // the reply (Block(1, 0)) and before the next user message (User(2)).
        Assert.Equal(TimelineOrderPolicy.Plan(1), root.GetProperty("seq").GetInt64());
        Assert.True(TimelineOrderPolicy.Plan(1) > TimelineOrderPolicy.Block(1, 0));
        Assert.True(TimelineOrderPolicy.Plan(1) < TimelineOrderPolicy.User(2));
    }

    /// <summary>
    /// publish_plan ends its turn, and the turn-end authoritative replay resets the JS timeline
    /// (clearing state.entries with it). The card is not transcript-derived, so the replay is the
    /// only thing that can put it back — dropping this path makes the card vanish the instant the
    /// publishing turn ends.
    /// </summary>
    [Fact]
    public void Replay_without_a_plan_run_emits_no_plan_card()
    {
        var messages = TranscriptWithPlanPublish();

        var events = ChatEventSerializer.BuildReplayEvents(messages, showToolCalls: true);

        Assert.DoesNotContain(events, json => json.Contains("PLAN_READY", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_card_slot_sorts_after_the_turn_but_before_the_next_turn()
    {
        Assert.True(TimelineOrderPolicy.Plan(1) > TimelineOrderPolicy.Block(1, 0));
        Assert.True(TimelineOrderPolicy.Plan(1) > TimelineOrderPolicy.Files(1));
        Assert.True(TimelineOrderPolicy.Plan(1) < TimelineOrderPolicy.User(2));
    }

    [Fact]
    public void SerializePlanReady_includes_seq_and_markdown()
    {
        var run = BuildRun();

        var json = ChatEventSerializer.SerializePlanReady(run, TimelineOrderPolicy.Plan(2));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("PLAN_READY", root.GetProperty("type").GetString());
        Assert.Equal(TimelineOrderPolicy.Plan(2), root.GetProperty("seq").GetInt64());
        Assert.Equal("# Ship it", root.GetProperty("markdown").GetString());
        Assert.False(root.GetProperty("built").GetBoolean());
        Assert.True(root.GetProperty("canAct").GetBoolean());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("todos").ValueKind);
        // The plan is memory-only, so no on-disk path is advertised to the UI.
        Assert.False(root.TryGetProperty("planPath", out _));
    }

    [Fact]
    public void SerializePlanReady_LocksActions_OutsideAwaitConfirm()
    {
        var run = BuildRun();
        run.Phase = PlanPhase.Draft;
        run.Status = PlanRunStatuses.Draft;
        run.IsRevisionTurn = true;

        var json = ChatEventSerializer.SerializePlanReady(run, TimelineOrderPolicy.Plan(2));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.False(root.GetProperty("built").GetBoolean());
        Assert.False(root.GetProperty("canAct").GetBoolean());
    }

    [Fact]
    public void SerializePlanReady_IncludesTodos_AndBuiltWhenDone()
    {
        var run = BuildRun();
        run.Todos =
        [
            new PlanTodoItem { Id = "step-1", Content = "Wire the UI" },
            new PlanTodoItem { Id = "step-2", Content = "Add tests" }
        ];
        run.Phase = PlanPhase.Done;
        run.Status = PlanRunStatuses.Approved;

        var json = ChatEventSerializer.SerializePlanReady(run);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.True(root.GetProperty("built").GetBoolean());
        Assert.False(root.GetProperty("canAct").GetBoolean());
        Assert.Equal(2, root.GetProperty("todos").GetArrayLength());
        Assert.Equal("Wire the UI", root.GetProperty("todos")[0].GetProperty("content").GetString());
    }

    [Fact]
    public void SerializePlanCleared_targets_the_run()
    {
        var json = ChatEventSerializer.SerializePlanCleared("run-42");
        using var document = JsonDocument.Parse(json);

        Assert.Equal("PLAN_CLEARED", document.RootElement.GetProperty("type").GetString());
        Assert.Equal("run-42", document.RootElement.GetProperty("runId").GetString());
    }

    private static List<ChatMessageViewModel> TranscriptWithPlanPublish()
    {
        var user = ChatMessage.CreateWithId(UserMessageId, MessageRole.User, "draft a plan");
        var publish = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-plan-1",
                "Tool `publish_plan` succeeded.",
                "",
                "Arguments: title = Ship it",
                "Summary: Plan published"));
        var assistant = ChatMessage.Create(MessageRole.Assistant, "Plan is ready.");

        return [new ChatMessageViewModel(user), new ChatMessageViewModel(publish), new ChatMessageViewModel(assistant)];
    }

    private static PlanRun BuildRun() => new()
    {
        Id = "run-plan-1",
        SessionId = "session-1",
        Phase = PlanPhase.AwaitConfirm,
        Status = PlanRunStatuses.AwaitingConfirmation,
        Title = "Ship it",
        PlanMarkdown = "# Ship it"
    };
}
