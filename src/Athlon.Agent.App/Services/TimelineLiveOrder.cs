using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Live seq helpers that number the same timeline <see cref="ChatEventSerializer.BuildReplayEvents"/>
/// projects. The display page can start mid-turn, so numbering from <c>Messages</c> alone
/// assigns the next user bubble a band the replay already used for the previous turn.
/// </summary>
internal static class TimelineLiveOrder
{
    public static List<ChatMessageViewModel> BuildTimeline(
        IReadOnlyList<ChatMessageViewModel> displayMessages,
        IReadOnlyList<ChatMessage> replayActivitySource)
    {
        if (replayActivitySource.Count > 0)
        {
            return SessionTurnUiController.ProjectActivitySourceViewModels(replayActivitySource);
        }

        return displayMessages as List<ChatMessageViewModel> ?? displayMessages.ToList();
    }

    public static long? UserSeq(
        IReadOnlyList<ChatMessageViewModel> timeline,
        string messageId,
        bool showToolCalls)
    {
        if (string.IsNullOrWhiteSpace(messageId) || timeline.Count == 0)
        {
            return null;
        }

        var segments = ChatTimelineProjector.BuildSegments(timeline, showToolCalls);
        long turnIndex = -1;
        foreach (var segment in segments)
        {
            turnIndex++;
            if (segment.UserMessages.Any(user =>
                    string.Equals(user.MessageId, messageId, StringComparison.Ordinal)))
            {
                return TimelineOrderPolicy.User(turnIndex);
            }
        }

        return null;
    }

    /// <summary>
    /// Replay assigns a separate segment index to the content half of a turn (user at N, content at
    /// N+1). Prefer the content segment when it exists; otherwise use the user segment index + 1.
    /// </summary>
    public static long? ContentTurnIndex(
        IReadOnlyList<ChatMessageViewModel> timeline,
        string? turnAnchorId,
        bool showToolCalls)
    {
        if (string.IsNullOrWhiteSpace(turnAnchorId) || timeline.Count == 0)
        {
            return null;
        }

        var segments = ChatTimelineProjector.BuildSegments(timeline, showToolCalls);
        long turnIndex = -1;
        long? userTurn = null;
        long? contentTurn = null;
        foreach (var segment in segments)
        {
            turnIndex++;
            if (!string.Equals(segment.TurnAnchorId, turnAnchorId, StringComparison.Ordinal))
            {
                continue;
            }

            if (segment.UserMessages.Count > 0)
            {
                userTurn = turnIndex;
            }

            if (segment.FileEdits.Count > 0 || segment.Blocks.Count > 0 || segment.HasPlanPublish)
            {
                contentTurn = turnIndex;
            }
        }

        if (contentTurn is { } content)
        {
            return content;
        }

        return userTurn is { } user ? user + 1 : null;
    }
}
