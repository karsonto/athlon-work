namespace Athlon.Agent.Core.ComputerUse;

/// <summary>Saved decision for one desktop application, mirroring dsh's application consent.</summary>
public enum CuaGrantDecision
{
    /// <summary>Never decided; the next approved operation records a decision.</summary>
    Unknown = 0,

    /// <summary>The user let the agent operate this application.</summary>
    Allowed = 1,

    /// <summary>The user refused; operations are rejected before reaching the desktop.</summary>
    Denied = 2
}

/// <summary>
/// One stored decision. <paramref name="AppKey"/> is the identity the provider can re-derive on a
/// later run (process name today, executable path once the native helper reports it).
/// </summary>
public sealed record CuaApplicationGrant(
    string AppKey,
    string DisplayName,
    CuaGrantDecision Decision,
    DateTimeOffset DecidedAt);

/// <summary>
/// Application-level consent store. The tool approval card remains the moment the user is asked;
/// recording the answer here is what lets a later run skip re-asking the same application and what
/// makes a refusal stick.
/// </summary>
public interface ICuaApplicationGrantStore
{
    Task<CuaGrantDecision> DecideAsync(string appKey, CancellationToken cancellationToken = default);

    Task RecordAsync(
        string appKey,
        string displayName,
        CuaGrantDecision decision,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CuaApplicationGrant>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Clears a saved decision so the next use asks again.</summary>
    Task RevokeAsync(string appKey, CancellationToken cancellationToken = default);
}

/// <summary>Session-only store used when persistence is unavailable (tests, CLI, sandboxed hosts).</summary>
public sealed class InMemoryCuaApplicationGrantStore : ICuaApplicationGrantStore
{
    private readonly Dictionary<string, CuaApplicationGrant> _grants = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public Task<CuaGrantDecision> DecideAsync(string appKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_grants.TryGetValue(appKey, out var grant) ? grant.Decision : CuaGrantDecision.Unknown);
        }
    }

    public Task RecordAsync(
        string appKey,
        string displayName,
        CuaGrantDecision decision,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _grants[appKey] = new CuaApplicationGrant(appKey, displayName, decision, DateTimeOffset.UtcNow);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CuaApplicationGrant>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<CuaApplicationGrant>>(_grants.Values.ToArray());
        }
    }

    public Task RevokeAsync(string appKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _grants.Remove(appKey);
        }

        return Task.CompletedTask;
    }
}
