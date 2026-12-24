using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Athlon.Agent.Core;
using Renci.SshNet.Common;

namespace Athlon.Agent.Infrastructure.Ssh;

/// <summary>
/// Per-root-session SSH/SFTP connection pool. Each root session keeps its own independent
/// connection slot, so switching the displayed session or running turns in several sessions
/// concurrently never tears down another session's in-use connection. Slots idle for
/// <see cref="IdleReclaimInterval"/> are disconnected and removed by a background reaper.
/// The last successful connect request is retained so the next tool call can reconnect
/// the same session automatically.
/// </summary>
public sealed class SshWorkspaceClient(IAppLogger logger)
    : ISshWorkspaceClient, ISshConnectionRegistry, IDisposable
{
    internal static readonly TimeSpan IdleReclaimInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ReaperPeriod = TimeSpan.FromMinutes(1);

    private readonly IAppLogger _logger = logger.ForContext("SshWorkspaceClient");
    private readonly ConcurrentDictionary<string, SshConnectionSlot> _slots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SshConnectRequest> _lastRequests = new(StringComparer.Ordinal);
    private volatile string? _defaultSessionId;
    private Timer? _reaper;
    private int _reaperStarted;

    /// <inheritdoc />
    public string? DefaultSessionId
    {
        get => _defaultSessionId;
        set => _defaultSessionId = value;
    }

    /// <summary>
    /// True when the connection slot for the current context (turn root session, falling back
    /// to <see cref="DefaultSessionId"/>) is connected, or the session still has a stored
    /// connect request that operations will use to reconnect.
    /// </summary>
    public bool IsConnected
    {
        get
        {
            var sessionId = ResolveSessionId();
            if (sessionId is null)
            {
                return false;
            }

            if (_slots.TryGetValue(sessionId, out var slot) && slot.IsConnected)
            {
                return true;
            }

            return _lastRequests.ContainsKey(sessionId);
        }
    }

    // ---- ISshConnectionRegistry ----

    /// <inheritdoc />
    public async Task EnsureConnectedAsync(
        string rootSessionId,
        SshConnectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSessionId);
        EnsureReaperStarted();

        // The idle reaper may remove a slot while we connect it; retry so the caller always
        // leaves this method with its session's slot present and connected.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var slot = _slots.GetOrAdd(rootSessionId, static (_, logger) => new SshConnectionSlot(logger), _logger);
            await slot.ConnectAsync(request, cancellationToken).ConfigureAwait(false);

            if (_slots.TryGetValue(rootSessionId, out var current) && ReferenceEquals(current, slot))
            {
                _lastRequests[rootSessionId] = request;
                return;
            }

            // The slot was reaped while we connected it. Re-adopt it, or fall back to the
            // slot another caller registered for the same session.
            if (_slots.TryAdd(rootSessionId, slot))
            {
                _lastRequests[rootSessionId] = request;
                return;
            }

            await slot.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(string rootSessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootSessionId))
        {
            return;
        }

        _lastRequests.TryRemove(rootSessionId, out _);
        if (_slots.TryRemove(rootSessionId, out var slot))
        {
            await slot.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        _lastRequests.Clear();
        var slots = _slots.Values.Distinct().ToArray();
        _slots.Clear();
        await Task.WhenAll(slots.Select(slot => slot.DisconnectAsync(cancellationToken))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool IsSessionConnected(string rootSessionId) =>
        !string.IsNullOrWhiteSpace(rootSessionId)
        && _slots.TryGetValue(rootSessionId, out var slot)
        && slot.IsConnected;

    // ---- ISshWorkspaceClient (routed operations) ----

    public Task<bool> FileExistsAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.FileExistsAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task<SshFileInfo> GetFileInfoAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.GetFileInfoAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task<SshFileInfo?> TryGetFileInfoAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.TryGetFileInfoAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task<string> ReadTextAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.ReadTextAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task<T> ReadViaStreamAsync<T>(
        string remotePath,
        Func<Stream, CancellationToken, Task<T>> reader,
        CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.ReadViaStreamAsync(remotePath, reader, ct), cancellationToken, retryOnDisconnect: true);

    public Task WriteTextAsync(string remotePath, string content, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.WriteTextAsync(remotePath, content, ct), cancellationToken, retryOnDisconnect: true);

    public Task DeleteFileAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.DeleteFileAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task DownloadFileAsync(string remotePath, string localPath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.DownloadFileAsync(remotePath, localPath, ct), cancellationToken, retryOnDisconnect: true);

    public Task UploadFileAsync(string localPath, string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.UploadFileAsync(localPath, remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public Task CreateDirectoryAsync(string remotePath, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.CreateDirectoryAsync(remotePath, ct), cancellationToken, retryOnDisconnect: true);

    public async IAsyncEnumerable<SshEntry> ListAsync(
        string remotePath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var slot = await ResolveConnectedSlotAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var entry in slot.ListAsync(remotePath, cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }

        slot.Touch();
    }

    public Task<SshCommandResult> ExecuteAsync(
        string command,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        // Reconnect before the command starts; do not re-run a command that already began.
        WithSlotAsync(
            (slot, ct) => slot.ExecuteAsync(command, workingDirectory, timeout, ct),
            cancellationToken,
            retryOnDisconnect: false);

    public Task<bool> HasCommandAsync(string commandName, CancellationToken cancellationToken = default) =>
        WithSlotAsync((slot, ct) => slot.HasCommandAsync(commandName, ct), cancellationToken, retryOnDisconnect: true);

    public void Dispose()
    {
        try
        {
            _reaper?.Dispose();
        }
        catch
        {
            // ignore
        }

        _reaper = null;
        _lastRequests.Clear();
        var slots = _slots.Values.Distinct().ToArray();
        _slots.Clear();
        foreach (var slot in slots)
        {
            try
            {
                slot.Dispose();
            }
            catch
            {
                // Keep disposing the remaining slots.
            }
        }
    }

    // ---- Routing, reconnect & reaper ----

    private string? ResolveSessionId()
    {
        var scoped = SshRootSessionScope.CurrentSessionId;
        if (!string.IsNullOrEmpty(scoped))
        {
            return scoped;
        }

        return _defaultSessionId;
    }

    private async Task<T> WithSlotAsync<T>(
        Func<SshConnectionSlot, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken,
        bool retryOnDisconnect)
    {
        var slot = await ResolveConnectedSlotAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await operation(slot, cancellationToken).ConfigureAwait(false);
            slot.Touch();
            return result;
        }
        catch (Exception ex) when (
            retryOnDisconnect
            && !cancellationToken.IsCancellationRequested
            && IsDisconnectException(ex))
        {
            _logger.Warning("SSH operation lost the connection; reconnecting: {Message}", ex.Message);
            await ReconnectCurrentAsync(cancellationToken).ConfigureAwait(false);
            slot = await ResolveConnectedSlotAsync(cancellationToken).ConfigureAwait(false);
            var result = await operation(slot, cancellationToken).ConfigureAwait(false);
            slot.Touch();
            return result;
        }
    }

    private async Task WithSlotAsync(
        Func<SshConnectionSlot, CancellationToken, Task> operation,
        CancellationToken cancellationToken,
        bool retryOnDisconnect)
    {
        await WithSlotAsync(async (slot, ct) =>
        {
            await operation(slot, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken, retryOnDisconnect).ConfigureAwait(false);
    }

    private async Task<SshConnectionSlot> ResolveConnectedSlotAsync(CancellationToken cancellationToken)
    {
        var sessionId = ResolveSessionId();
        if (sessionId is not null
            && _slots.TryGetValue(sessionId, out var slot)
            && slot.IsConnected)
        {
            return slot;
        }

        if (sessionId is not null && _lastRequests.ContainsKey(sessionId))
        {
            await ReconnectCurrentAsync(cancellationToken).ConfigureAwait(false);
            if (_slots.TryGetValue(sessionId, out slot) && slot.IsConnected)
            {
                return slot;
            }
        }

        throw new InvalidOperationException("SSH not connected");
    }

    private async Task ReconnectCurrentAsync(CancellationToken cancellationToken)
    {
        var sessionId = ResolveSessionId();
        if (sessionId is null || !_lastRequests.TryGetValue(sessionId, out var request))
        {
            throw new InvalidOperationException("SSH not connected");
        }

        _logger.Information("SSH reconnecting session={SessionId} host={Host}", sessionId, request.Host);
        await EnsureConnectedAsync(sessionId, request, cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsDisconnectException(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SshConnectionException
                or SshOperationTimeoutException
                or ObjectDisposedException
                or SocketException
                or IOException)
            {
                return true;
            }

            if (current is InvalidOperationException
                && current.Message.Contains("SSH not connected", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void EnsureReaperStarted()
    {
        if (Volatile.Read(ref _reaperStarted) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _reaperStarted, 1, 0) != 0)
        {
            return;
        }

        _reaper = new Timer(
            static state => ((SshWorkspaceClient)state!).ReapIdleSlots(),
            this,
            ReaperPeriod,
            ReaperPeriod);
    }

    private async void ReapIdleSlots()
    {
        try
        {
            var cutoff = DateTime.UtcNow - IdleReclaimInterval;
            foreach (var pair in _slots)
            {
                var slot = pair.Value;
                if (slot.LastUsedUtc > cutoff)
                {
                    continue;
                }

                // Never reap a slot while a command is executing on it.
                if (!slot._gate.Wait(0))
                {
                    continue;
                }

                try
                {
                    // Remove before disconnecting so a concurrent EnsureConnectedAsync creates a
                    // fresh slot instead of waiting on (and then reconnecting) a reaped one.
                    // Keep the last connect request so the next tool call can reconnect.
                    if (!_slots.TryRemove(new KeyValuePair<string, SshConnectionSlot>(pair.Key, slot)))
                    {
                        // A newer slot replaced this one; leave it alone.
                        continue;
                    }

                    _logger.Information(
                        "SSH connection idle-reclaimed session={SessionId} idleSince={IdleSince:O}",
                        pair.Key,
                        slot.LastUsedUtc);
                    // The gate is already held (see slot._gate.Wait above), so run the core
                    // disconnect directly instead of re-acquiring the gate.
                    await slot.DisconnectCoreAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warning("SSH idle reaper failed for session {SessionId}: {Message}", pair.Key, ex.Message);
                }
                finally
                {
                    slot._gate.Release();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("SSH idle reaper scan failed: {Message}", ex.Message);
        }
    }

    /// <summary>Shell-escapes a single argument for a remote POSIX command line.</summary>
    internal static string ShellQuote(string value) => SshConnectionSlot.ShellQuote(value);

}
