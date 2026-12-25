namespace Athlon.Agent.Core;

/// <summary>
/// A timeline row the chat surface is currently showing. Live user bubbles keep the
/// id minted by the UI; the durable transcript stores a different id for the same turn.
/// </summary>
public readonly record struct DisplayedTimelineMessage(string Id, MessageRole Role, string Content);

/// <summary>
/// Maps a bubble's displayed id onto the durable human-track id used by delete,
/// edit, regenerate and fork. Assistant ids already match the transcript; only
/// live user rows need pairing.
/// </summary>
public static class SessionDisplayedUserIdResolver
{
    public static string Resolve(
        string messageId,
        IReadOnlyList<DisplayedTimelineMessage> displayed,
        IReadOnlyList<ChatMessage> humanTrack)
    {
        if (string.IsNullOrWhiteSpace(messageId) || humanTrack.Count == 0)
        {
            return messageId;
        }

        foreach (var message in humanTrack)
        {
            if (string.Equals(message.Id, messageId, StringComparison.Ordinal))
            {
                return messageId;
            }
        }

        var displayedIndex = -1;
        for (var i = 0; i < displayed.Count; i++)
        {
            if (string.Equals(displayed[i].Id, messageId, StringComparison.Ordinal))
            {
                displayedIndex = i;
                break;
            }
        }

        if (displayedIndex < 0 || displayed[displayedIndex].Role != MessageRole.User)
        {
            return messageId;
        }

        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in displayed)
        {
            foreach (var message in humanTrack)
            {
                if (string.Equals(message.Id, row.Id, StringComparison.Ordinal))
                {
                    claimed.Add(message.Id);
                    break;
                }
            }
        }

        for (var i = 0; i < displayed.Count; i++)
        {
            var row = displayed[i];
            if (row.Role != MessageRole.User || claimed.Contains(row.Id) || HumanHasId(humanTrack, row.Id))
            {
                continue;
            }

            var durable = FindDurableUser(displayed, i, humanTrack, claimed);
            if (durable is null)
            {
                continue;
            }

            claimed.Add(durable.Id);
            if (i == displayedIndex)
            {
                return durable.Id;
            }
        }

        return messageId;
    }

    private static ChatMessage? FindDurableUser(
        IReadOnlyList<DisplayedTimelineMessage> displayed,
        int displayedIndex,
        IReadOnlyList<ChatMessage> humanTrack,
        HashSet<string> claimed)
    {
        var content = displayed[displayedIndex].Content;
        var anchor = FindPreviousDurableAnchor(displayed, displayedIndex, humanTrack);

        ChatMessage? contentMatch = null;
        ChatMessage? nextUser = null;
        for (var i = anchor + 1; i < humanTrack.Count; i++)
        {
            var candidate = humanTrack[i];
            if (candidate.Role != MessageRole.User || claimed.Contains(candidate.Id))
            {
                continue;
            }

            nextUser ??= candidate;
            if (string.Equals(candidate.Content, content, StringComparison.Ordinal))
            {
                contentMatch = candidate;
                break;
            }
        }

        return contentMatch ?? nextUser;
    }

    private static int FindPreviousDurableAnchor(
        IReadOnlyList<DisplayedTimelineMessage> displayed,
        int displayedIndex,
        IReadOnlyList<ChatMessage> humanTrack)
    {
        for (var i = displayedIndex - 1; i >= 0; i--)
        {
            for (var h = 0; h < humanTrack.Count; h++)
            {
                if (string.Equals(humanTrack[h].Id, displayed[i].Id, StringComparison.Ordinal))
                {
                    return h;
                }
            }
        }

        return -1;
    }

    private static bool HumanHasId(IReadOnlyList<ChatMessage> humanTrack, string id)
    {
        foreach (var message in humanTrack)
        {
            if (string.Equals(message.Id, id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
