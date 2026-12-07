namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Caps the messages sent to the summary model. The oldest messages are dropped at a
/// pairing-safe boundary; the first real user message (the task) and earlier checkpoint
/// summaries are always kept because the new summary cannot recover them from anywhere else.
/// </summary>
public static class SummaryInputFitter
{
    public sealed record Result(IReadOnlyList<ChatMessage> Messages, int DroppedCount);

    public static Result Fit(
        IReadOnlyList<ChatMessage> messages,
        int maxTokens,
        ContextCompactionSettings settings,
        double calibrationMultiplier = 1.0)
    {
        if (messages.Count == 0 || maxTokens <= 0)
        {
            return new Result(messages, 0);
        }

        var multiplier = calibrationMultiplier > 0 ? calibrationMultiplier : 1.0;
        var tokens = new int[messages.Count];
        var total = 0;
        for (var i = 0; i < messages.Count; i++)
        {
            tokens[i] = (int)Math.Ceiling(ContextTokenEstimator.EstimateMessage(
                messages[i],
                settings.IncludeReasoningInModelContext,
                settings.RequestHistoryHygiene) * multiplier);
            total += tokens[i];
        }

        if (total <= maxTokens)
        {
            return new Result(messages, 0);
        }

        var firstUser = -1;
        for (var i = 0; i < messages.Count; i++)
        {
            if (CheckpointHistoryBuilder.IsRetainableUserMessage(messages[i]))
            {
                firstUser = i;
                break;
            }
        }

        bool IsPinned(int index) =>
            index == firstUser || SummaryMessageBuilder.IsSummaryMessage(messages[index]);

        var balancedBefore = ConversationCutoffPlanner.ComputeBalancedPrefixEnds(messages);
        var kept = total;
        var start = 0;
        for (var i = 0; i < messages.Count - 1 && kept > maxTokens; i++)
        {
            if (!IsPinned(i))
            {
                kept -= tokens[i];
            }

            start = i + 1;
        }

        while (start < messages.Count - 1
               && (!balancedBefore[start] || messages[start].Role == MessageRole.Tool))
        {
            if (!IsPinned(start))
            {
                kept -= tokens[start];
            }

            start++;
        }

        var output = new List<ChatMessage>();
        var dropped = 0;
        for (var i = 0; i < start; i++)
        {
            if (IsPinned(i))
            {
                output.Add(messages[i]);
            }
            else
            {
                dropped++;
            }
        }

        if (dropped == 0)
        {
            return new Result(messages, 0);
        }

        output.Add(ChatMessage.Create(
            MessageRole.User,
            $"[{dropped} earlier messages omitted to fit the summary request.]"));
        for (var i = start; i < messages.Count; i++)
        {
            output.Add(messages[i]);
        }

        return new Result(output, dropped);
    }
}
