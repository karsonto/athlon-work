using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Tests;

public sealed class CheckpointCompactionTests
{
    [Fact]
    public void TrySplit_RetainsRecentUsersWithinTokenBudget()
    {
        var messages = new List<ChatMessage>();
        for (var i = 0; i < 10; i++)
        {
            messages.Add(ChatMessage.Create(MessageRole.User, $"user-{i}-" + new string('x', 400)));
            messages.Add(ChatMessage.Create(MessageRole.Assistant, $"ok-{i}"));
        }

        var split = CheckpointHistoryBuilder.TrySplit(messages, retainUserTokenBudget: 200);
        Assert.NotNull(split);
        Assert.NotEmpty(split!.PrefixToSummarize);
        Assert.NotEmpty(split.RetainedUsers);
        Assert.All(split.RetainedUsers, m => Assert.Equal(MessageRole.User, m.Role));
        Assert.True(split.SummarizedEndExclusive > 0);
        Assert.True(split.SummarizedEndExclusive < messages.Count);
    }

    [Fact]
    public void TrySplit_KeepsPairingTailWhenToolCallsOpen()
    {
        var messages = new List<ChatMessage>
        {
            ChatMessage.Create(MessageRole.User, "old task"),
            ChatMessage.Create(MessageRole.Assistant, "done"),
            ChatMessage.Create(MessageRole.User, "new task"),
            ChatMessage.Create(
                MessageRole.Assistant,
                string.Empty,
                toolCalls: [new AgentToolCall("c1", "file_read", new Dictionary<string, string> { ["path"] = "a.txt" })]),
            ChatMessage.Create(MessageRole.Tool, "ToolCallId: c1\ncontent")
        };

        var split = CheckpointHistoryBuilder.TrySplit(messages, retainUserTokenBudget: 50_000);
        Assert.NotNull(split);
        Assert.Contains(split!.RetainedUsers, m => m.Content!.Contains("new task", StringComparison.Ordinal));
        // Open tool group at end must remain pairing-complete in retained suffix.
        var retained = split.RetainedUsers.Concat(split.PairingTail).ToList();
        Assert.Contains(retained, m => m.Role == MessageRole.Assistant);
        Assert.Contains(retained, m => m.Role == MessageRole.Tool);
    }

    [Fact]
    public void TrySplit_SummarizesAnswersBetweenRetainedUsers()
    {
        var messages = new List<ChatMessage>
        {
            ChatMessage.Create(MessageRole.User, "u1"),
            ChatMessage.Create(MessageRole.Assistant, "a1"),
            ChatMessage.Create(MessageRole.User, "u2"),
            ToolCall("c1"),
            ToolResult("c1"),
            ChatMessage.Create(MessageRole.Assistant, "a2"),
            ChatMessage.Create(MessageRole.User, "u3"),
            ChatMessage.Create(MessageRole.Assistant, "a3")
        };

        var split = CheckpointHistoryBuilder.TrySplit(messages, retainUserTokenBudget: 20_000, maxRetainedUserMessages: 20);

        Assert.NotNull(split);
        Assert.Equal(["u1", "u2", "u3"], split!.RetainedUsers.Select(m => m.Content));
        AssertNoMessageLost(messages, split);
    }

    [Fact]
    public void TrySplit_TrimsLongActiveTurnAndKeepsTaskVerbatim()
    {
        var messages = new List<ChatMessage> { ChatMessage.Create(MessageRole.User, "original task") };
        for (var i = 0; i < 6; i++)
        {
            messages.Add(ToolCall($"t{i}"));
            messages.Add(ToolResult($"t{i}", new string('x', 5_000)));
        }

        var split = CheckpointHistoryBuilder.TrySplit(
            messages,
            retainUserTokenBudget: 20_000,
            maxRetainedUserMessages: 20,
            retainTailTokenBudget: 5_000);

        Assert.NotNull(split);
        Assert.Equal("original task", Assert.Single(split!.RetainedUsers).Content);
        Assert.InRange(split.PairingTail.Count, 1, messages.Count - 2);
        Assert.Equal(MessageRole.Assistant, split.PairingTail[0].Role);
        AssertNoMessageLost(messages, split);
    }

    [Fact]
    public void TrySplit_ReturnsNullWhenActiveTurnFitsAndNothingWouldBeReplaced()
    {
        var messages = new List<ChatMessage> { ChatMessage.Create(MessageRole.User, "task") };
        for (var i = 0; i < 3; i++)
        {
            messages.Add(ToolCall($"t{i}"));
            messages.Add(ToolResult($"t{i}"));
        }

        Assert.Null(CheckpointHistoryBuilder.TrySplit(messages, retainUserTokenBudget: 20_000));
    }

    [Fact]
    public void SummarizeAll_RequirePairingBalance_RejectsOpenToolCall()
    {
        var messages = new List<ChatMessage>
        {
            ChatMessage.Create(MessageRole.User, "task"),
            ToolCall("open")
        };

        Assert.Null(CheckpointHistoryBuilder.SummarizeAll(messages));
        var forced = CheckpointHistoryBuilder.SummarizeAll(messages, requirePairingBalance: false);
        Assert.NotNull(forced);
        Assert.Empty(forced!.RetainedUsers);
        Assert.Empty(forced.PairingTail);
        Assert.Equal(messages.Count, forced.PrefixToSummarize.Count);
    }

    [Fact]
    public void SummaryInputFitter_DropsOldestAtPairingBoundaryAndKeepsTask()
    {
        var messages = new List<ChatMessage> { ChatMessage.Create(MessageRole.User, "original task") };
        for (var i = 0; i < 6; i++)
        {
            messages.Add(ToolCall($"t{i}"));
            messages.Add(ToolResult($"t{i}", new string('x', 5_000)));
        }

        var fitted = SummaryInputFitter.Fit(messages, maxTokens: 5_000, new ContextCompactionSettings());

        Assert.True(fitted.DroppedCount > 0);
        Assert.Equal("original task", fitted.Messages[0].Content);
        Assert.Contains("omitted", fitted.Messages[1].Content, StringComparison.Ordinal);
        Assert.Equal(MessageRole.Assistant, fitted.Messages[2].Role);
        Assert.True(ConversationCutoffPlanner.IsPairingBalancedInRange(fitted.Messages, 2, fitted.Messages.Count));
        Assert.Equal(messages[^1].Id, fitted.Messages[^1].Id);
    }

    private static ChatMessage ToolCall(string id) =>
        ChatMessage.Create(
            MessageRole.Assistant,
            string.Empty,
            toolCalls: [new AgentToolCall(id, "file_read", new Dictionary<string, string> { ["path"] = id + ".txt" })]);

    private static ChatMessage ToolResult(string id, string body = "content") =>
        ChatMessage.Create(MessageRole.Tool, $"ToolCallId: {id}\n{body}");

    private static void AssertNoMessageLost(
        IReadOnlyList<ChatMessage> messages,
        CheckpointHistoryBuilder.CheckpointSplit split)
    {
        var covered = split.PrefixToSummarize
            .Concat(split.RetainedUsers)
            .Concat(split.PairingTail)
            .Select(m => m.Id)
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(messages, m => Assert.Contains(m.Id, covered));
    }

    [Fact]
    public void ResolveRetainUserTokenBudget_OverflowUsesTighterCap()
    {
        var settings = new ContextCompactionSettings
        {
            RetainRecentUserMaxTokens = 20_000,
            OverflowRetainRecentUserMaxTokens = 8_000
        };

        Assert.Equal(
            20_000,
            CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(settings, ContextPressureLevel.Critical, force: false));
        Assert.Equal(
            8_000,
            CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(settings, ContextPressureLevel.Overflow, force: false));
        Assert.Equal(
            8_000,
            CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(settings, ContextPressureLevel.Critical, force: true));
    }

    [Fact]
    public void DynamicCompactionPlan_OnlyCheckpoints_NoPruneFlags()
    {
        var settings = new ContextCompactionSettings
        {
            DynamicCompaction = new DynamicCompactionSettings { Enabled = true, TargetUtilization = 0.80 }
        };
        var conversation = new[] { ChatMessage.Create(MessageRole.User, "hi") };
        var budget = new ContextBudgetSnapshot(100_000, 8_000, 10_000, 70_000, 80_000, 0.9);
        var plan = DynamicCompactionPlan.Create(
            ContextPressureLevel.Critical,
            budget,
            conversation,
            settings,
            force: false);

        Assert.True(plan.ApplyConversationCompact);
        Assert.Equal(
            Math.Min(settings.RetainRecentUserMaxTokens, budget.HistoryBudget / 4),
            plan.RetainUserTokenBudget);
    }

    [Fact]
    public void TemplateSummaryBuilder_EmitsCheckpointSections()
    {
        var prefix = new List<ChatMessage>
        {
            ChatMessage.Create(MessageRole.User, "finish migration"),
            ChatMessage.Create(MessageRole.Assistant, "working")
        };
        var summary = TemplateSummaryBuilder.Build(prefix, new ContextCompactionSettings(), null);
        Assert.Contains("CONTEXT CHECKPOINT", summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SESSION INTENT", summary, StringComparison.Ordinal);
        Assert.Contains("finish migration", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void IsFixedOverheadDominating_WhenOverheadConsumesWindow()
    {
        var budget = new ContextBudgetSnapshot(10_000, 1_000, 8_000, 500, 500, 1.0);
        Assert.True(ContextPressureEvaluator.IsFixedOverheadDominating(
            budget,
            new ContextCompactionSettings { FixedOverheadDominatesRatio = 0.85 }));
    }
}
