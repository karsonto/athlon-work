using System.Collections.Concurrent;

namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Process-local in-memory event log used when no file store is registered (tests / fallback).
/// Not a silent no-op: <see cref="CommitMessageAsync"/> and compaction must observe appended rows.
/// </summary>
public sealed class NullSessionEventStore : ISessionEventStore
{
    public static NullSessionEventStore Instance { get; } = new();

    private readonly ConcurrentDictionary<string, List<SessionEvent>> _logs =
        new(StringComparer.Ordinal);

    public Task<long> PeekNextSeqAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var events = GetOrEmpty(sessionId);
        lock (events)
        {
            return Task.FromResult(events.Count == 0 ? 1L : events[^1].Seq + 1);
        }
    }

    public Task AppendAsync(
        string sessionId,
        SessionEvent sessionEvent,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.CompletedTask;
        }

        var events = _logs.GetOrAdd(sessionId, static _ => new List<SessionEvent>());
        lock (events)
        {
            events.Add(sessionEvent);
        }

        return Task.CompletedTask;
    }

    public Task AppendManyAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> sessionEvents,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionEvents.Count == 0)
        {
            return Task.CompletedTask;
        }

        var events = _logs.GetOrAdd(sessionId, static _ => new List<SessionEvent>());
        lock (events)
        {
            events.AddRange(sessionEvents);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SessionEvent>> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var events = GetOrEmpty(sessionId);
        lock (events)
        {
            return Task.FromResult<IReadOnlyList<SessionEvent>>(events.ToArray());
        }
    }

    public async Task<IReadOnlyList<SessionEvent>> LoadOrSynthesizeAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> fallbackMessages,
        CancellationToken cancellationToken = default)
    {
        var existing = await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (existing.Count > 0)
        {
            return existing;
        }

        var synthesized = SessionEventSynthesizer.FromMessages(fallbackMessages);
        if (synthesized.Count > 0)
        {
            await AppendManyAsync(sessionId, synthesized, cancellationToken).ConfigureAwait(false);
        }

        return synthesized;
    }

    private List<SessionEvent> GetOrEmpty(string sessionId) =>
        string.IsNullOrWhiteSpace(sessionId)
            ? new List<SessionEvent>()
            : _logs.GetOrAdd(sessionId, static _ => new List<SessionEvent>());
}
