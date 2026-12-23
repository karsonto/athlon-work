using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Answers "is the transcript already on screen exactly what this rebuild would produce?".
///
/// <para>A session switch paints twice: once from the paged display snapshot (first paint), then
/// again after the full payload is adopted so a compacted/stale display cache cannot survive. The
/// second paint calls <c>Messages.Clear()</c> and reposts the whole timeline, which is both the
/// largest remaining cost of a switch and the reason the content visibly blinks and the restored
/// scroll position is lost. When the adopted page is message-for-message what first paint already
/// rendered, replaying it changes nothing and can be skipped.</para>
///
/// <para>Comparison is deliberately strict so a skip can only ever preserve what was already
/// correct: same count, and for each position the same id, role, text, tool-call payload, reasoning
/// and attachment set. Anything else — an appended message, a streamed rewrite, a tool turning
/// from running to done — fails the check and the caller falls back to the normal rebuild.
/// Activity-source backfill is not part of this check: a tail page may start mid-turn, and the
/// extra prefix exists only so replay can keep that turn's user row.</para>
/// </summary>
internal static class SessionDisplayEquivalence
{
    /// <summary>
    /// True when <paramref name="left"/> and <paramref name="right"/> would render identically.
    /// </summary>
    public static bool AreEquivalent(
        IReadOnlyList<ChatMessage>? left,
        IReadOnlyList<ChatMessage>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!AreEquivalent(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreEquivalent(ChatMessage left, ChatMessage right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        // Id + role first: they reject almost any drift for the cost of a reference/length compare,
        // which keeps the common "content changed" case cheap on long tool outputs.
        if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)
            || left.Role != right.Role)
        {
            return false;
        }

        return string.Equals(left.Content, right.Content, StringComparison.Ordinal)
            && string.Equals(left.ReasoningContent, right.ReasoningContent, StringComparison.Ordinal)
            && string.Equals(left.ToolCallsJson, right.ToolCallsJson, StringComparison.Ordinal)
            && SameAttachments(left.ImageAttachments, right.ImageAttachments);
    }

    private static bool SameAttachments(
        IReadOnlyList<ImageAttachment>? left,
        IReadOnlyList<ImageAttachment>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        if (leftCount == 0)
        {
            return true;
        }

        for (var i = 0; i < leftCount; i++)
        {
            var a = left![i];
            var b = right![i];
            if (!string.Equals(a.FileName, b.FileName, StringComparison.Ordinal)
                || !string.Equals(a.MimeType, b.MimeType, StringComparison.Ordinal)
                || !string.Equals(a.DataUrl, b.DataUrl, StringComparison.Ordinal)
                || !string.Equals(a.LocalPath, b.LocalPath, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
