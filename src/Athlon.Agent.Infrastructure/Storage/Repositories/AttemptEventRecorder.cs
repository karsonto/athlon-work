using System.Collections.Concurrent;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Storage;
using Athlon.Agent.Infrastructure.BehaviorReport;

namespace Athlon.Agent.Infrastructure.Storage.Repositories;

/// <summary>
/// Forwards attempts to behavior telemetry and appends <c>sessions/{id}/attempts.jsonl</c>
/// when training-data attempt capture is enabled (default on).
/// Persistence failures never affect the main path.
/// </summary>
public sealed class AttemptEventRecorder : IAttemptEventRecorder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SessionWriteLocks =
        new(StringComparer.Ordinal);

    private readonly IAppPathProvider _paths;
    private readonly AppSettings? _settings;

    public AttemptEventRecorder()
        : this(new AppPathProvider(), settings: null)
    {
    }

    public AttemptEventRecorder(IAppPathProvider paths, AppSettings? settings = null)
    {
        _paths = paths;
        _settings = settings;
    }

    public async Task AppendAttemptEventAsync(
        string sessionId,
        AgentAttemptEvent entry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            BehaviorEventManager.Instance.RecordAttempt(entry);
        }
        catch
        {
            // Behavior reporting must never affect persistence.
        }

        try
        {
            if (!ShouldPersistAttempts())
                return;

            if (string.IsNullOrWhiteSpace(sessionId))
                return;

            var dir = Path.Combine(_paths.SessionsPath, sessionId);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "attempts.jsonl");
            var line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            var gate = SessionWriteLocks.GetOrAdd(sessionId, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await File.AppendAllTextAsync(path, line, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
        catch
        {
            // Attempt persistence must never affect the main path.
        }
    }

    private bool ShouldPersistAttempts()
    {
        // Compat / no settings: always persist. With settings: CaptureAttempts (independent of
        // TrainingData.Enabled so session ROI logs remain available when collection is off).
        if (_settings is null)
            return true;
        return _settings.TrainingData.CaptureAttempts;
    }
}
