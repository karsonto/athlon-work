namespace Athlon.Agent.Core;

/// <summary>
/// Locates the user turn that owns a message and lists every user turn from that
/// point to the end of the transcript. Edit / regenerate truncate from that user
/// message so later turns do not stay attached to a rewritten prompt.
/// </summary>
public static class SessionTurnRewrite
{
    public static ChatMessage? FindOwningUserMessage(
        IReadOnlyList<ChatMessage> messages,
        string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messages.Count == 0)
        {
            return null;
        }

        var index = -1;
        for (var i = 0; i < messages.Count; i++)
        {
            if (string.Equals(messages[i].Id, messageId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return null;
        }

        for (var i = index; i >= 0; i--)
        {
            if (messages[i].Role == MessageRole.User)
            {
                return messages[i];
            }
        }

        return null;
    }

    public static IReadOnlyList<string> UserIdsFrom(
        IReadOnlyList<ChatMessage> messages,
        string userMessageId)
    {
        var ids = new List<string>();
        var started = false;
        foreach (var message in messages)
        {
            if (!started)
            {
                if (message.Role == MessageRole.User
                    && string.Equals(message.Id, userMessageId, StringComparison.Ordinal))
                {
                    started = true;
                    ids.Add(message.Id);
                }

                continue;
            }

            if (message.Role == MessageRole.User)
            {
                ids.Add(message.Id);
            }
        }

        return ids;
    }
}
