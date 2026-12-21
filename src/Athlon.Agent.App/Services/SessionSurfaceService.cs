using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.App.Services;

/// <summary>
/// App-facing surface helpers. History mutations go through <see cref="SessionSurfaceAccess"/>;
/// <c>conversation.jsonl</c> is display materialization only.
/// </summary>
public sealed class SessionSurfaceService(
    ISessionEventStore eventStore,
    SessionSurfaceAccess sessionSurface,
    ICompactionSurfaceStore? surfaceStore = null,
    IFileStorageService? storage = null)
{
    public Task<IReadOnlyList<ChatMessage>> LoadHumanTrackAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        sessionSurface.ResolveHumanAsync(session, cancellationToken);

    public Task<IReadOnlyList<ChatMessage>> LoadModelSurfaceAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        sessionSurface.ResolveModelAsync(session, cancellationToken);

    public Task<AgentSession> SyncModelCacheAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        sessionSurface.SyncModelCacheAsync(session, cancellationToken);

    public Task<AgentSession> CommitMessageAsync(
        AgentSession session,
        ChatMessage message,
        CancellationToken cancellationToken = default) =>
        sessionSurface.CommitMessageAsync(session, message, cancellationToken);

    public Task<AgentSession> CommitClearAsync(
        AgentSession session,
        CancellationToken cancellationToken = default) =>
        sessionSurface.CommitClearAsync(session, cancellationToken);

    public Task<AgentSession> CommitDeleteTurnAsync(
        AgentSession session,
        string userMessageId,
        CancellationToken cancellationToken = default) =>
        sessionSurface.CommitDeleteTurnAsync(session, userMessageId, cancellationToken);

    /// <summary>
    /// Expands a Summary message into shadowed originals for the human timeline.
    /// </summary>
    public async Task<CompactionHistoryExpander.Result> ExpandSummaryAsync(
        AgentSession session,
        string summaryMessageId,
        CancellationToken cancellationToken = default)
    {
        var surfaces = surfaceStore is null
            ? Array.Empty<CompactionSurfaceRecord>()
            : await surfaceStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var catalog = storage is null
            ? new Dictionary<string, ChatMessage>(StringComparer.Ordinal)
            : await storage.LoadTranscriptMessageCatalogAsync(session.Id, cancellationToken)
                .ConfigureAwait(false);

        var events = await eventStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var fromEvents = new Dictionary<string, ChatMessage>(catalog, StringComparer.Ordinal);
        foreach (var evt in events)
        {
            if (evt.Message is not null)
            {
                fromEvents[evt.Message.Id] = evt.Message;
            }
        }

        var summary = session.Messages.FirstOrDefault(m =>
            string.Equals(m.Id, summaryMessageId, StringComparison.Ordinal));
        if (summary is null)
        {
            summary = events
                .Select(e => e.Message)
                .FirstOrDefault(m => m is not null && string.Equals(m.Id, summaryMessageId, StringComparison.Ordinal));
        }

        if (summary is null)
        {
            return new CompactionHistoryExpander.Result(Array.Empty<ChatMessage>(), [summaryMessageId]);
        }

        return CompactionHistoryExpander.Expand([summary], surfaces, fromEvents);
    }
}
