namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Event-log is the session history source of truth. <see cref="AgentSession.Messages"/> is only a
/// projected model-surface cache rewritten after each commit (DSH-aligned; no dual-write).
/// </summary>
public sealed class SessionSurfaceAccess(ISessionEventStore? eventStore = null)
{
    private readonly ISessionEventStore _eventStore = eventStore ?? NullSessionEventStore.Instance;

    public Task<IReadOnlyList<ChatMessage>> ResolveModelAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        ResolveAsync(session, human: false, cancellationToken);

    public Task<IReadOnlyList<ChatMessage>> ResolveHumanAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        ResolveAsync(session, human: true, cancellationToken);

    /// <summary>
    /// Appends or single-node-replaces <paramref name="message"/> on the event log, then rewrites
    /// <see cref="AgentSession.Messages"/> from the model projection.
    /// </summary>
    public async Task<AgentSession> CommitMessageAsync(
        AgentSession session,
        ChatMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(message);

        await _eventStore.LoadOrSynthesizeAsync(session.Id, session.Messages, cancellationToken)
            .ConfigureAwait(false);

        var events = await _eventStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var existingSeq = SurfaceProjector.FindModelSurfaceSeq(events, message.Id);
        var nextSeq = await _eventStore.PeekNextSeqAsync(session.Id, cancellationToken)
            .ConfigureAwait(false);

        if (existingSeq is { } seq)
        {
            await _eventStore.AppendAsync(
                    session.Id,
                    SessionEvent.SurfaceReplace(
                        nextSeq,
                        message,
                        SurfaceOp.CreateReplace(seq, seq),
                        [seq],
                        [message.Id]),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await _eventStore.AppendAsync(
                    session.Id,
                    SessionEvent.MessageAppend(nextSeq, message),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return await SyncModelCacheAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AgentSession> CommitClearAsync(
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await _eventStore.LoadOrSynthesizeAsync(session.Id, session.Messages, cancellationToken)
            .ConfigureAwait(false);
        var nextSeq = await _eventStore.PeekNextSeqAsync(session.Id, cancellationToken)
            .ConfigureAwait(false);
        await _eventStore.AppendAsync(session.Id, SessionEvent.SurfaceClear(nextSeq), cancellationToken)
            .ConfigureAwait(false);
        return await SyncModelCacheAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AgentSession> CommitDeleteTurnAsync(
        AgentSession session,
        string userMessageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(userMessageId))
        {
            return session;
        }

        await _eventStore.LoadOrSynthesizeAsync(session.Id, session.Messages, cancellationToken)
            .ConfigureAwait(false);
        var nextSeq = await _eventStore.PeekNextSeqAsync(session.Id, cancellationToken)
            .ConfigureAwait(false);
        await _eventStore.AppendAsync(
                session.Id,
                SessionEvent.SurfaceDeleteTurn(nextSeq, userMessageId),
                cancellationToken)
            .ConfigureAwait(false);
        return await SyncModelCacheAsync(session, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rewrites <see cref="AgentSession.Messages"/> from the event-log model projection when the log
    /// is non-empty (including an empty projection after Clear).
    /// </summary>
    public async Task<AgentSession> SyncModelCacheAsync(
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var events = await _eventStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        if (events.Count == 0)
        {
            return session;
        }

        var projected = SurfaceProjector.ProjectModelSurface(events);
        if (SurfaceProjector.ModelSurfaceMatches(events, session.Messages))
        {
            return session;
        }

        return session.WithMessages(projected);
    }

    private async Task<IReadOnlyList<ChatMessage>> ResolveAsync(
        AgentSession session,
        bool human,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var events = await _eventStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        if (events.Count == 0)
        {
            // Legacy sessions until the first Commit synthesizes a log.
            return ChatMessageSurface.DistinctById(session.Messages);
        }

        return human
            ? SessionSurface.GetHumanTrack(session, events)
            : SessionSurface.GetModelSurface(session, events);
    }
}
