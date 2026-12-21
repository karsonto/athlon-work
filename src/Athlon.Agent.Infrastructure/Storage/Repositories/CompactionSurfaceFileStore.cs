using System.Text.Json;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Infrastructure.Storage;

namespace Athlon.Agent.Infrastructure.Storage.Repositories;

/// <summary>
/// Side-channel store for compaction surface records: one append-only
/// <c>compaction.jsonl</c> per session, beside the session's other artifacts.
///
/// <para>This is a separate file rather than an addition to <c>session.json</c> or
/// <c>conversation.jsonl</c> on purpose. Sessions written before this feature have no such file and
/// read back as "no records", so old sessions keep behaving exactly as they do today; a newer build
/// writing the file leaves the older stores untouched, so downgrading loses only the audit trail.</para>
///
/// <para>Reads tolerate a malformed or partially written line by skipping it: a truncated final line
/// is the normal outcome of a crash mid-append, and losing one audit row must not make the session
/// unreadable.</para>
/// </summary>
public sealed class CompactionSurfaceFileStore(SessionDirectoryService sessionDirectories)
    : ICompactionSurfaceStore
{
    private const string FileName = "compaction.jsonl";

    public async Task AppendAsync(
        string sessionId,
        CompactionSurfaceRecord record,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || record.IsEmpty)
        {
            return;
        }

        using (await SessionWriteLock.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false))
        {
            var path = GetPath(sessionId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var line = JsonSerializer.Serialize(record, JsonFileStore.JsonLineOptions) + Environment.NewLine;
            await FileIoRetry.RunAsync(
                () => File.AppendAllTextAsync(path, line, SessionDirectoryService.Utf8Bom, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<CompactionSurfaceRecord>> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(sessionId);
        if (string.IsNullOrWhiteSpace(sessionId) || !File.Exists(path))
        {
            return Array.Empty<CompactionSurfaceRecord>();
        }

        var records = new List<CompactionSurfaceRecord>();
        string[] lines;
        try
        {
            lines = await FileIoRetry.RunAsync(
                () => File.ReadAllLinesAsync(path, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return Array.Empty<CompactionSurfaceRecord>();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var record = JsonSerializer.Deserialize<CompactionSurfaceRecord>(
                    line.TrimStart('\uFEFF'),
                    JsonFileStore.JsonLineOptions);
                if (record is { } parsed)
                {
                    records.Add(parsed);
                }
            }
            catch (JsonException)
            {
                // A partially written trailing line after a crash; the rest of the file is still good.
            }
        }

        return records;
    }

    public async Task<IReadOnlySet<string>> LoadShadowedIdsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var records = await LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (records.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            foreach (var id in record.ShadowedMessageIds)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private string GetPath(string sessionId) =>
        Path.Combine(sessionDirectories.GetSessionDirectory(sessionId), FileName);
}
