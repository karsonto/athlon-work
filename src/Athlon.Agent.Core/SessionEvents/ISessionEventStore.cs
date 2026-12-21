namespace Athlon.Agent.Core.SessionEvents;

/// <summary>Append-only persistence for <see cref="SessionEvent"/> rows.</summary>
public interface ISessionEventStore
{
    Task<long> PeekNextSeqAsync(string sessionId, CancellationToken cancellationToken = default);

    Task AppendAsync(
        string sessionId,
        SessionEvent sessionEvent,
        CancellationToken cancellationToken = default);

    Task AppendManyAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> sessionEvents,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionEvent>> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads events, or synthesizes from <paramref name="fallbackMessages"/> when the log is absent.
    /// </summary>
    Task<IReadOnlyList<SessionEvent>> LoadOrSynthesizeAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> fallbackMessages,
        CancellationToken cancellationToken = default);
}
