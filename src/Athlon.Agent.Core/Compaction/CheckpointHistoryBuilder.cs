using Athlon.Agent.Core.Plan;

namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Codex-style checkpoint reshape: everything before a budgeted tail of the active turn is
/// summarized; recent real user messages (token budget from newest) are also kept verbatim.
/// Compacted history = summary + retained users + tail.
/// </summary>
public static class CheckpointHistoryBuilder
{
    /// <param name="PrefixToSummarize">
    /// Every message before the tail, retained users included, so assistant answers and tool
    /// results between retained users are covered by the summary instead of being dropped.
    /// </param>
    /// <param name="RetainedUsers">Recent real user messages kept verbatim (all precede the tail).</param>
    /// <param name="PairingTail">Pairing-safe, budgeted suffix of the active turn kept verbatim.</param>
    /// <param name="SummarizedEndExclusive">Index where the tail starts.</param>
    public sealed record CheckpointSplit(
        IReadOnlyList<ChatMessage> PrefixToSummarize,
        IReadOnlyList<ChatMessage> RetainedUsers,
        IReadOnlyList<ChatMessage> PairingTail,
        int SummarizedEndExclusive);

    // Shares of the history budget the verbatim parts may take. Configured budgets are absolute, so
    // without this cap a small window or a large tool catalog leaves the compacted history above the
    // trigger and every round re-summarizes without making progress.
    private const double MaxRetainUserShareOfHistory = 0.25;
    private const double MaxRetainTailShareOfHistory = 0.20;

    public static int ResolveRetainUserTokenBudget(
        ContextCompactionSettings settings,
        ContextPressureLevel pressure,
        bool force,
        ContextBudgetSnapshot? budget = null)
    {
        var configured = force || pressure == ContextPressureLevel.Overflow
            ? settings.OverflowRetainRecentUserMaxTokens
            : settings.RetainRecentUserMaxTokens;
        return Math.Max(512, CapByHistoryShare(configured, budget, MaxRetainUserShareOfHistory));
    }

    public static int ResolveRetainTailTokenBudget(
        ContextCompactionSettings settings,
        ContextPressureLevel pressure,
        bool force,
        ContextBudgetSnapshot? budget = null)
    {
        var configured = force || pressure == ContextPressureLevel.Overflow
            ? settings.OverflowRetainActiveTurnTailMaxTokens
            : settings.RetainActiveTurnTailMaxTokens;
        return Math.Max(0, CapByHistoryShare(configured, budget, MaxRetainTailShareOfHistory));
    }

    private static int CapByHistoryShare(int configured, ContextBudgetSnapshot? budget, double share) =>
        budget is { HistoryBudget: > 0 }
            ? Math.Min(configured, (int)(budget.HistoryBudget * share))
            : configured;

    /// <summary>
    /// Splits the conversation into a prefix to summarize, recent user messages to keep verbatim,
    /// and a pairing-safe tail of the active turn. Returns null when nothing would be replaced.
    /// </summary>
    public static CheckpointSplit? TrySplit(
        IReadOnlyList<ChatMessage> conversation,
        int retainUserTokenBudget,
        int maxRetainedUserMessages = int.MaxValue,
        int? retainTailTokenBudget = null,
        RequestHistoryHygieneSettings? hygiene = null)
    {
        if (conversation.Count <= 1)
        {
            return null;
        }

        retainUserTokenBudget = Math.Max(0, retainUserTokenBudget);
        maxRetainedUserMessages = Math.Max(1, maxRetainedUserMessages);
        var tailBudget = Math.Max(0, retainTailTokenBudget ?? retainUserTokenBudget);

        var lastUserIndex = -1;
        for (var i = conversation.Count - 1; i >= 0; i--)
        {
            if (IsRetainableUserMessage(conversation[i]))
            {
                lastUserIndex = i;
                break;
            }
        }

        var balancedBefore = ConversationCutoffPlanner.ComputeBalancedPrefixEnds(conversation);
        var tailStart = ResolveTailStart(conversation, lastUserIndex + 1, tailBudget, balancedBefore, hygiene);
        if (tailStart <= 0)
        {
            return null;
        }

        var retainedUsers = SelectRecentUserIndices(conversation, tailStart, retainUserTokenBudget, maxRetainedUserMessages)
            .Select(i => conversation[i])
            .ToList();
        if (tailStart - retainedUsers.Count <= 0)
        {
            return null;
        }

        return new CheckpointSplit(
            conversation.Take(tailStart).ToList(),
            retainedUsers,
            conversation.Skip(tailStart).ToList(),
            tailStart);
    }

    /// <summary>
    /// Summarizes the whole conversation with nothing kept verbatim. Used when a session handoff
    /// note already carries the task skeleton, and as a manual-compact fallback when
    /// <see cref="TrySplit"/> finds nothing to replace. When
    /// <paramref name="requirePairingBalance"/> is true (default), returns null while a tool call
    /// is still open; handoff-backed compact passes false so an oversized active turn can still be
    /// fully replaced by summary + note.
    /// </summary>
    public static CheckpointSplit? SummarizeAll(
        IReadOnlyList<ChatMessage> conversation,
        bool requirePairingBalance = true)
    {
        if (conversation.Count == 0)
        {
            return null;
        }

        if (requirePairingBalance
            && !ConversationCutoffPlanner.IsPairingBalancedBefore(conversation, conversation.Count))
        {
            return null;
        }

        return new CheckpointSplit(
            conversation.ToList(),
            Array.Empty<ChatMessage>(),
            Array.Empty<ChatMessage>(),
            conversation.Count);
    }

    /// <summary>
    /// Earliest index in <c>[regionStart, Count]</c> where a tail within <paramref name="budget"/>
    /// can start without orphaning a tool result. When even the smallest safe tail exceeds the
    /// budget it is kept anyway; when the region has no safe start the search continues earlier.
    /// </summary>
    private static int ResolveTailStart(
        IReadOnlyList<ChatMessage> conversation,
        int regionStart,
        int budget,
        bool[] balancedBefore,
        RequestHistoryHygieneSettings? hygiene)
    {
        var count = conversation.Count;
        var best = -1;
        var tokens = 0;
        for (var start = count; start >= Math.Max(1, regionStart); start--)
        {
            if (start < count)
            {
                tokens += ContextTokenEstimator.EstimateMessage(conversation[start], hygiene: hygiene);
            }

            if (!IsTailStartSafe(conversation, start, balancedBefore))
            {
                continue;
            }

            if (tokens <= budget)
            {
                best = start;
                continue;
            }

            if (best < 0)
            {
                best = start;
            }

            break;
        }

        if (best >= 0)
        {
            return best;
        }

        for (var start = Math.Min(regionStart, count) - 1; start >= 1; start--)
        {
            if (IsTailStartSafe(conversation, start, balancedBefore))
            {
                return start;
            }
        }

        return -1;
    }

    private static bool IsTailStartSafe(IReadOnlyList<ChatMessage> conversation, int start, bool[] balancedBefore) =>
        balancedBefore[start]
        && (start >= conversation.Count || conversation[start].Role != MessageRole.Tool);

    private static List<int> SelectRecentUserIndices(
        IReadOnlyList<ChatMessage> conversation,
        int endExclusive,
        int retainUserTokenBudget,
        int maxRetainedUserMessages)
    {
        var indices = new List<int>();
        if (retainUserTokenBudget <= 0)
        {
            return indices;
        }

        var remaining = retainUserTokenBudget;
        for (var i = Math.Min(endExclusive, conversation.Count) - 1; i >= 0; i--)
        {
            if (indices.Count >= maxRetainedUserMessages)
            {
                break;
            }

            var message = conversation[i];
            if (!IsRetainableUserMessage(message))
            {
                continue;
            }

            var tokens = Math.Max(1, ContextTokenEstimator.EstimateMessage(message));
            if (tokens > remaining && indices.Count > 0)
            {
                break;
            }

            indices.Add(i);
            if (tokens > remaining)
            {
                break;
            }

            remaining -= tokens;
        }

        indices.Reverse();
        return indices;
    }

    public static bool IsRetainableUserMessage(ChatMessage message) =>
        message.Role == MessageRole.User
        && !SummaryMessageBuilder.IsSummaryMessage(message)
        && !SessionHandoffNote.IsHandoffMessage(message)
        && !ApprovedPlanPrompt.IsApprovedPlanMessage(message);
}
