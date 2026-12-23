namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Model/human surfaces must not carry two rows with the same <see cref="ChatMessage.Id"/>.
/// Duplicate ids make <c>ToDictionary(message =&gt; message.Id)</c> throw and abort the turn.
/// </summary>
public static class ChatMessageSurface
{
    /// <summary>
    /// Keeps the first slot of each id and the last body, so a later duplicate append
    /// updates content without moving the row.
    /// </summary>
    public static IReadOnlyList<ChatMessage> DistinctById(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count <= 1)
        {
            return messages;
        }

        Dictionary<string, int>? indexById = null;
        List<ChatMessage>? distinct = null;
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (indexById is null)
            {
                indexById = new Dictionary<string, int>(messages.Count, StringComparer.Ordinal);
                distinct = new List<ChatMessage>(messages.Count);
            }

            if (indexById.TryGetValue(message.Id, out var existing))
            {
                distinct![existing] = message;
                continue;
            }

            indexById[message.Id] = distinct!.Count;
            distinct.Add(message);
        }

        return distinct ?? messages;
    }
}
