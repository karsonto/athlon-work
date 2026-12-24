using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class TimelineLiveOrderTests
{
    [Fact]
    public void UserSeq_after_mid_turn_page_matches_replay_activity_source()
    {
        var user = ChatMessage.Create(MessageRole.User, "do the work");
        var tool = CreateToolMessage("grep", "call-1", "Tool `grep`\nSummary: 3 matches");
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");
        var nextUser = ChatMessage.Create(MessageRole.User, "continue");

        var displayPage = new[]
        {
            new ChatMessageViewModel(tool),
            new ChatMessageViewModel(assistant),
            new ChatMessageViewModel(nextUser),
        };
        var activitySource = new[] { user, tool, assistant, nextUser };

        var pageSeq = TimelineLiveOrder.UserSeq(displayPage, nextUser.Id, showToolCalls: true);
        var replayTimeline = TimelineLiveOrder.BuildTimeline(displayPage, activitySource);
        var replaySeq = TimelineLiveOrder.UserSeq(replayTimeline, nextUser.Id, showToolCalls: true);

        Assert.Equal(TimelineOrderPolicy.User(1), pageSeq);
        Assert.Equal(TimelineOrderPolicy.User(2), replaySeq);
        Assert.True(replaySeq > pageSeq);
    }

    [Fact]
    public void ContentTurnIndex_after_mid_turn_page_matches_replay_activity_source()
    {
        var user = ChatMessage.Create(MessageRole.User, "do the work");
        var tool = CreateToolMessage("grep", "call-1", "Tool `grep`\nSummary: 3 matches");
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");

        var displayPage = new[]
        {
            new ChatMessageViewModel(tool),
            new ChatMessageViewModel(assistant),
        };
        var activitySource = new[] { user, tool, assistant };

        var pageIndex = TimelineLiveOrder.ContentTurnIndex(displayPage, user.Id, showToolCalls: true);
        var replayTimeline = TimelineLiveOrder.BuildTimeline(displayPage, activitySource);
        var replayIndex = TimelineLiveOrder.ContentTurnIndex(replayTimeline, user.Id, showToolCalls: true);

        Assert.Null(pageIndex);
        Assert.Equal(1, replayIndex);
    }

    private static ChatMessage CreateToolMessage(string toolName, string toolCallId, string content)
    {
        var body = string.Join(
            Environment.NewLine,
            $"ToolCallId: {toolCallId}",
            $"Tool `{toolName}` succeeded.",
            "",
            content);
        return ChatMessage.Create(MessageRole.Tool, body);
    }
}
