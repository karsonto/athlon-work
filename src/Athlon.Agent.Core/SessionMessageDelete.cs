namespace Athlon.Agent.Core;

/// <summary>
/// Removes a user turn from the session history: the chosen user message and every following
/// non-user message until the next user message (exclusive).
/// </summary>
public static class SessionMessageDelete
{
    /// <summary>
    /// Returns a new message list with the user turn removed, or <c>null</c> when
    /// <paramref name="messageId"/> is missing or not a user message.
    /// </summary>
    public static IReadOnlyList<ChatMessage>? TryRemoveUserTurn(
        IReadOnlyList<ChatMessage> messages,
        string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messages.Count == 0)
        {
            return null;
        }

        var start = -1;
        for (var index = 0; index < messages.Count; index++)
        {
            if (!string.Equals(messages[index].Id, messageId, StringComparison.Ordinal))
            {
                continue;
            }

            if (messages[index].Role != MessageRole.User)
            {
                return null;
            }

            start = index;
            break;
        }

        if (start < 0)
        {
            return null;
        }

        var endExclusive = messages.Count;
        for (var index = start + 1; index < messages.Count; index++)
        {
            if (messages[index].Role == MessageRole.User)
            {
                endExclusive = index;
                break;
            }
        }

        var kept = new List<ChatMessage>(messages.Count - (endExclusive - start));
        for (var index = 0; index < messages.Count; index++)
        {
            if (index >= start && index < endExclusive)
            {
                continue;
            }

            kept.Add(messages[index]);
        }

        return kept;
    }
}
