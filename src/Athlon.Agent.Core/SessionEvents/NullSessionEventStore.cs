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
            return Task.FromResult(events.Count == 0 ? 1L : events.Max(static evt => evt.Seq) + 1);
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
            events.Add(SessionEventLog.PrepareAppend(events, sessionEvent));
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
            AppendManyUnlocked(events, sessionEvents);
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

    public Task<IReadOnlyList<SessionEvent>> LoadOrSynthesizeAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> fallbackMessages,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.FromResult<IReadOnlyList<SessionEvent>>(Array.Empty<SessionEvent>());
        }

        var events = _logs.GetOrAdd(sessionId, static _ => new List<SessionEvent>());
        lock (events)
        {
            if (events.Count > 0)
            {
                return Task.FromResult<IReadOnlyList<SessionEvent>>(events.ToArray());
            }

            var synthesized = SessionEventSynthesizer.FromMessages(fallbackMessages);
            AppendManyUnlocked(events, synthesized);
            return Task.FromResult<IReadOnlyList<SessionEvent>>(events.ToArray());
        }
    }

    private static void AppendManyUnlocked(List<SessionEvent> events, IReadOnlyList<SessionEvent> sessionEvents)
    {
        foreach (var sessionEvent in sessionEvents)
        {
            events.Add(SessionEventLog.PrepareAppend(events, sessionEvent));
        }
    }

    private List<SessionEvent> GetOrEmpty(string sessionId) =>
        string.IsNullOrWhiteSpace(sessionId)
            ? new List<SessionEvent>()
            : _logs.GetOrAdd(sessionId, static _ => new List<SessionEvent>());
}
