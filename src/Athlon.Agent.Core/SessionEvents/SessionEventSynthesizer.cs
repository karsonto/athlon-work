namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Builds a synthetic event log for sessions that predate <c>events.jsonl</c>.
/// </summary>
public static class SessionEventSynthesizer
{
    /// <summary>
    /// One <see cref="SessionEventKind.MessageAppend"/> per message in current model surface order.
    /// Human track equals model surface until richer migration merges transcripts.
    /// </summary>
    public static IReadOnlyList<SessionEvent> FromMessages(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var unique = ChatMessageSurface.DistinctById(messages);
        var events = new List<SessionEvent>(unique.Count);
        long seq = 1;
        foreach (var message in unique)
        {
            events.Add(SessionEvent.MessageAppend(seq++, message));
        }

        return events;
    }
}
