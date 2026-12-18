using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Pure parsing rules for replaying a "files changed" card back to the Team task that produced it.
/// Session state stays with the caller: every input arrives as a parameter.
/// </summary>
internal static class TeamTaskReplayScan
{
    /// <summary>Strips the "files:" card prefix; null when no usable anchor remains.</summary>
    public static string? ResolveAnchor(string? entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return null;
        }

        var anchor = entryId.StartsWith("files:", StringComparison.Ordinal)
            ? entryId["files:".Length..]
            : entryId;
        return string.IsNullOrWhiteSpace(anchor) ? null : anchor;
    }

    /// <summary>Index of the message whose Id equals <paramref name="anchor"/>; -1 when absent.</summary>
    public static int IndexOfAnchor(IReadOnlyList<ChatMessage> messages, string anchor)
    {
        var index = -1;
        for (var i = 0; i < messages.Count; i++)
        {
            if (string.Equals(messages[i].Id, anchor, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        return index;
    }

    /// <summary>
    /// Team task ids referenced after <paramref name="startIndex"/>, first occurrence wins
    /// (case-insensitive), stopping at the next User or Compaction message.
    /// </summary>
    public static IReadOnlyList<string> CollectTaskIdsAfter(IReadOnlyList<ChatMessage> messages, int startIndex)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taskIds = new List<string>();
        for (var i = startIndex + 1; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Role is MessageRole.User or MessageRole.Compaction)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(message.Content)
                || !TeamChatArtifacts.TryParseTeamTaskIdFromContent(message.Content, out var taskId)
                || !seen.Add(taskId))
            {
                continue;
            }

            taskIds.Add(taskId);
        }

        return taskIds;
    }
}
