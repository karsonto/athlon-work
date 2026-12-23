namespace Athlon.Agent.Core.SessionEvents;

/// <summary>Resolves model / human views of a session from the event log (or Messages cache).</summary>
public static class SessionSurface
{
    /// <summary>
    /// Model-visible history. Prefer projecting <paramref name="events"/> when present;
    /// otherwise the <see cref="AgentSession.Messages"/> cache (legacy until first Commit).
    /// </summary>
    public static IReadOnlyList<ChatMessage> GetModelSurface(
        AgentSession session,
        IReadOnlyList<SessionEvent>? events = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (events is { Count: > 0 })
        {
            return SurfaceProjector.ProjectModelSurface(events);
        }

        return ChatMessageSurface.DistinctById(session.Messages);
    }

    public static IReadOnlyList<ChatMessage> GetHumanTrack(
        AgentSession session,
        IReadOnlyList<SessionEvent>? events = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (events is { Count: > 0 })
        {
            return SurfaceProjector.ProjectHumanTrack(events);
        }

        return ChatMessageSurface.DistinctById(session.Messages);
    }
}
