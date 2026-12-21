using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Tests;

public sealed class CompactionHistoryExpanderTests
{
    [Fact]
    public void Expand_ReplacesSummaryWithShadowedMessages_AndDropsCompactionAudit()
    {
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
        var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
        var summary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nsummary");
        var audit = ChatMessage.CreateWithId("c1", MessageRole.Compaction, "audit");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "later");

        var surfaces = new[]
        {
            new CompactionSurfaceRecord(
                CompactionId: "cmp-1",
                SummaryMessageId: "s1",
                ShadowedMessageIds: ["u1", "a1"],
                RetainedMessageIds: ["u2"],
                TokensBefore: 100,
                TokensAfter: 20,
                RecordedAt: DateTimeOffset.UtcNow)
        };
        var catalog = new Dictionary<string, ChatMessage>(StringComparer.Ordinal)
        {
            ["u1"] = u1,
            ["a1"] = a1,
            ["s1"] = summary,
            ["u2"] = u2
        };

        var result = CompactionHistoryExpander.Expand([audit, summary, u2], surfaces, catalog);

        Assert.Equal(["u1", "a1", "u2"], result.ExpandedMessages.Select(m => m.Id).ToArray());
        Assert.Empty(result.UnresolvedSummaryIds);
    }

    [Fact]
    public void Expand_RecursivelyExpandsNestedSummaries()
    {
        var u0 = ChatMessage.CreateWithId("u0", MessageRole.User, "oldest");
        var oldSummary = ChatMessage.CreateWithId(
            "s0",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nold");
        var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "mid");
        var newSummary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nnew");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "tail");

        var surfaces = new[]
        {
            new CompactionSurfaceRecord(
                "cmp-0",
                "s0",
                ["u0"],
                ["u1"],
                40,
                10,
                DateTimeOffset.UtcNow),
            new CompactionSurfaceRecord(
                "cmp-1",
                "s1",
                ["s0", "u1"],
                ["u2"],
                80,
                15,
                DateTimeOffset.UtcNow)
        };
        var catalog = new Dictionary<string, ChatMessage>(StringComparer.Ordinal)
        {
            ["u0"] = u0,
            ["s0"] = oldSummary,
            ["u1"] = u1,
            ["s1"] = newSummary,
            ["u2"] = u2
        };

        var result = CompactionHistoryExpander.Expand([newSummary, u2], surfaces, catalog);

        Assert.Equal(["u0", "u1", "u2"], result.ExpandedMessages.Select(m => m.Id).ToArray());
        Assert.Empty(result.UnresolvedSummaryIds);
    }

    [Fact]
    public void Expand_KeepsSummary_WhenCatalogMissesShadowedId()
    {
        var summary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nsummary");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "later");
        var surfaces = new[]
        {
            new CompactionSurfaceRecord(
                "cmp-1",
                "s1",
                ["u1", "a1"],
                ["u2"],
                100,
                20,
                DateTimeOffset.UtcNow)
        };
        var catalog = new Dictionary<string, ChatMessage>(StringComparer.Ordinal)
        {
            ["u1"] = ChatMessage.CreateWithId("u1", MessageRole.User, "only one"),
            ["s1"] = summary,
            ["u2"] = u2
        };

        var result = CompactionHistoryExpander.Expand([summary, u2], surfaces, catalog);

        Assert.Equal(["s1", "u2"], result.ExpandedMessages.Select(m => m.Id).ToArray());
        Assert.Equal(["s1"], result.UnresolvedSummaryIds);
    }

    [Fact]
    public void Expand_KeepsSummary_WhenSurfaceRecordMissing()
    {
        var summary = ChatMessage.CreateWithId(
            "s1",
            MessageRole.Summary,
            ConversationCompactionDefaults.SummaryMessageMarker + "\nsummary");
        var u2 = ChatMessage.CreateWithId("u2", MessageRole.User, "later");
        var catalog = new Dictionary<string, ChatMessage>(StringComparer.Ordinal)
        {
            ["u1"] = ChatMessage.CreateWithId("u1", MessageRole.User, "hidden"),
            ["s1"] = summary
        };

        var result = CompactionHistoryExpander.Expand(
            [summary, u2],
            Array.Empty<CompactionSurfaceRecord>(),
            catalog);

        Assert.Equal(["s1", "u2"], result.ExpandedMessages.Select(m => m.Id).ToArray());
        Assert.Equal(["s1"], result.UnresolvedSummaryIds);
    }
}
