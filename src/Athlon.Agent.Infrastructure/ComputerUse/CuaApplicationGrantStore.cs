using System.Text.Json;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// Durable application-consent store backed by a JSON file. Decisions survive restarts so an
/// application the user already refused is never offered again, which is what dsh's saved grants
/// do; <see cref="RevokeAsync"/> clears the entry so the next use asks once more.
/// </summary>
public sealed class JsonCuaApplicationGrantStore : ICuaApplicationGrantStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, CuaApplicationGrant>? _cache;

    public JsonCuaApplicationGrantStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? DefaultPath() : path;
    }

    public static string DefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".athlon-agent",
            "computer-use-grants.json");

    public async Task<CuaGrantDecision> DecideAsync(string appKey, CancellationToken cancellationToken = default)
    {
        var grants = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return grants.TryGetValue(appKey, out var grant) ? grant.Decision : CuaGrantDecision.Unknown;
    }

    public async Task RecordAsync(
        string appKey,
        string displayName,
        CuaGrantDecision decision,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var grants = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            grants[appKey] = new CuaApplicationGrant(appKey, displayName, decision, DateTimeOffset.UtcNow);
            await SaveLockedAsync(grants, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CuaApplicationGrant>> ListAsync(CancellationToken cancellationToken = default)
    {
        var grants = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return grants.Values
            .OrderByDescending(grant => grant.DecidedAt)
            .ToArray();
    }

    public async Task RevokeAsync(string appKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var grants = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            if (!grants.Remove(appKey))
            {
                return;
            }

            await SaveLockedAsync(grants, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, CuaApplicationGrant>> LoadAsync(CancellationToken cancellationToken)
    {
        if (_cache is not null)
        {
            return _cache;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, CuaApplicationGrant>> LoadLockedAsync(CancellationToken cancellationToken)
    {
        if (_cache is not null)
        {
            return _cache;
        }

        _cache = new Dictionary<string, CuaApplicationGrant>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_path))
        {
            return _cache;
        }

        try
        {
            await using var stream = File.OpenRead(_path);
            var stored = await JsonSerializer
                .DeserializeAsync<List<CuaApplicationGrant>>(stream, SerializerOptions, cancellationToken)
                .ConfigureAwait(false);
            foreach (var grant in stored ?? [])
            {
                if (!string.IsNullOrWhiteSpace(grant.AppKey))
                {
                    _cache[grant.AppKey] = grant;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable file must not disable computer use: start from no decisions.
            _cache.Clear();
        }

        return _cache;
    }

    private async Task SaveLockedAsync(
        Dictionary<string, CuaApplicationGrant> grants,
        CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var stream = File.Create(_path);
            await JsonSerializer
                .SerializeAsync(stream, grants.Values.ToArray(), SerializerOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Persistence is best effort; the in-memory cache still reflects the decision.
        }
    }
}
