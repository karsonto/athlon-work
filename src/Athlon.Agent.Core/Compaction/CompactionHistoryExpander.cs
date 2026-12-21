namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Expands Summary placeholders in a fork prefix back into the messages they shadowed,
/// using <see cref="CompactionSurfaceRecord"/> + a transcript message catalog.
/// </summary>
public static class CompactionHistoryExpander
{
    public sealed record Result(
        IReadOnlyList<ChatMessage> ExpandedMessages,
        IReadOnlyList<string> UnresolvedSummaryIds);

    public static Result Expand(
        IReadOnlyList<ChatMessage> prefix,
        IReadOnlyList<CompactionSurfaceRecord> surfaces,
        IReadOnlyDictionary<string, ChatMessage> catalog)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(surfaces);
        ArgumentNullException.ThrowIfNull(catalog);

        var bySummaryId = new Dictionary<string, CompactionSurfaceRecord>(StringComparer.Ordinal);
        foreach (var record in surfaces)
        {
            if (string.IsNullOrWhiteSpace(record.SummaryMessageId) || record.IsEmpty)
            {
                continue;
            }

            bySummaryId[record.SummaryMessageId] = record;
        }

        var unresolved = new List<string>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var expanded = ExpandMessages(prefix, bySummaryId, catalog, unresolved, visiting);
        return new Result(expanded, unresolved);
    }

    private static List<ChatMessage> ExpandMessages(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyDictionary<string, CompactionSurfaceRecord> bySummaryId,
        IReadOnlyDictionary<string, ChatMessage> catalog,
        List<string> unresolved,
        HashSet<string> visiting)
    {
        var result = new List<ChatMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (message.Role == MessageRole.Compaction)
            {
                continue;
            }

            if (!SummaryMessageBuilder.IsSummaryMessage(message))
            {
                result.Add(message);
                continue;
            }

            if (!bySummaryId.TryGetValue(message.Id, out var record))
            {
                result.Add(message);
                AddUnresolved(unresolved, message.Id);
                continue;
            }

            if (!visiting.Add(message.Id))
            {
                result.Add(message);
                AddUnresolved(unresolved, message.Id);
                continue;
            }

            var shadowed = new List<ChatMessage>(record.ShadowedMessageIds.Count);
            var missing = false;
            foreach (var id in record.ShadowedMessageIds)
            {
                if (!catalog.TryGetValue(id, out var restored))
                {
                    missing = true;
                    break;
                }

                shadowed.Add(restored);
            }

            if (missing)
            {
                visiting.Remove(message.Id);
                result.Add(message);
                AddUnresolved(unresolved, message.Id);
                continue;
            }

            result.AddRange(ExpandMessages(shadowed, bySummaryId, catalog, unresolved, visiting));
            visiting.Remove(message.Id);
        }

        return result;
    }

    private static void AddUnresolved(List<string> unresolved, string summaryId)
    {
        if (unresolved.Exists(id => string.Equals(id, summaryId, StringComparison.Ordinal)))
        {
            return;
        }

        unresolved.Add(summaryId);
    }
}
