using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Infrastructure.Storage;

namespace Athlon.Agent.Infrastructure.Storage.Repositories;

/// <summary>Append-only <c>events.jsonl</c> beside other session artifacts.</summary>
public sealed class SessionEventFileStore(SessionDirectoryService sessionDirectories) : ISessionEventStore
{
    private const string FileName = "events.jsonl";

    public async Task<long> PeekNextSeqAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var events = await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return events.Count == 0 ? 1L : events[^1].Seq + 1;
    }

    public async Task AppendAsync(
        string sessionId,
        SessionEvent sessionEvent,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        using (await SessionWriteLock.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false))
        {
            var existing = await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
            var prepared = SessionEventLog.PrepareAppend(existing, sessionEvent);
            await AppendPreparedAsync(sessionId, [prepared], cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task AppendManyAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> sessionEvents,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionEvents.Count == 0)
        {
            return;
        }

        using (await SessionWriteLock.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false))
        {
            await AppendManyUnlockedAsync(sessionId, sessionEvents, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<SessionEvent>> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(sessionId);
        if (!File.Exists(path))
        {
            return Array.Empty<SessionEvent>();
        }

        var list = new List<SessionEvent>();
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var evt = JsonSerializer.Deserialize<SessionEvent>(line, JsonFileStore.JsonLineOptions);
                if (evt is not null)
                {
                    list.Add(evt);
                }
            }
            catch (JsonException)
            {
                // Skip truncated trailing lines (crash mid-append), same as compaction.jsonl.
            }
        }

        list.Sort(static (a, b) => a.Seq.CompareTo(b.Seq));
        return list;
    }

    public async Task<IReadOnlyList<SessionEvent>> LoadOrSynthesizeAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> fallbackMessages,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Array.Empty<SessionEvent>();
        }

        using (await SessionWriteLock.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false))
        {
            var existing = await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
            if (existing.Count > 0)
            {
                return existing;
            }

            var synthesized = SessionEventSynthesizer.FromMessages(fallbackMessages);
            if (synthesized.Count > 0)
            {
                await AppendManyUnlockedAsync(sessionId, synthesized, cancellationToken).ConfigureAwait(false);
                return await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
            }

            return synthesized;
        }
    }

    private async Task AppendManyUnlockedAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> sessionEvents,
        CancellationToken cancellationToken)
    {
        var existing = (await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false)).ToList();
        var prepared = new List<SessionEvent>(sessionEvents.Count);
        foreach (var sessionEvent in sessionEvents)
        {
            var next = SessionEventLog.PrepareAppend(existing, sessionEvent);
            prepared.Add(next);
            existing.Add(next);
        }

        await AppendPreparedAsync(sessionId, prepared, cancellationToken).ConfigureAwait(false);
    }

    private async Task AppendPreparedAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> sessionEvents,
        CancellationToken cancellationToken)
    {
        var path = GetPath(sessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var builder = new System.Text.StringBuilder();
        foreach (var sessionEvent in sessionEvents)
        {
            builder.AppendLine(JsonSerializer.Serialize(sessionEvent, JsonFileStore.JsonLineOptions));
        }

        await FileIoRetry.RunAsync(
            () => File.AppendAllTextAsync(path, builder.ToString(), SessionDirectoryService.Utf8Bom, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private string GetPath(string sessionId) =>
        Path.Combine(sessionDirectories.GetSessionDirectory(sessionId), FileName);
}
