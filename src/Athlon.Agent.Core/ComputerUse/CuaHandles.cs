using System.Collections.Concurrent;

namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Logical application handle, mirroring dsh's <c>CuaApp.appHandle</c>.
///
/// P1 keeps the handle logical: it names the window title / process the caller selected instead of
/// a native handle. The native helper phase (P3) replaces the payload, not this contract.
/// </summary>
public sealed record CuaAppHandle(
    string Id,
    string Title,
    string ProcessName,
    int? MonitorIndex);

/// <summary>Logical window handle, mirroring dsh's <c>CuaWindow.windowId</c>.</summary>
public sealed record CuaWindowHandle(
    string Id,
    string AppId,
    string Title,
    string ProcessName,
    int? MonitorIndex,
    long Hwnd = 0,
    int ProcessId = 0);

/// <summary>
/// Observation snapshot for one app/window, mirroring dsh's <c>snapshotId</c>. Element ids from the
/// accessibility tree are only valid while their snapshot is the latest one for that app.
/// </summary>
public sealed record CuaSnapshotHandle(
    string Id,
    string? AppId,
    string? WindowId,
    string FrameId,
    string Title,
    string ProcessName);

/// <summary>
/// Handles owned by one Agent session. dsh retains app/window objects across program calls; this is
/// the equivalent lifetime, dropped when the session's computer-use state is released.
/// </summary>
public sealed class CuaSessionHandles
{
    private readonly Dictionary<string, CuaAppHandle> _apps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CuaWindowHandle> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CuaSnapshotHandle> _snapshots = new(StringComparer.Ordinal);
    private int _next;

    public IReadOnlyCollection<CuaAppHandle> Apps => _apps.Values;

    public IReadOnlyCollection<CuaWindowHandle> Windows => _windows.Values;

    public string NewId(string prefix) => $"{prefix}-{++_next}";

    public CuaAppHandle AddApp(string title, string processName, int? monitorIndex)
    {
        var handle = new CuaAppHandle(NewId("app"), title, processName, monitorIndex);
        _apps[handle.Id] = handle;
        return handle;
    }

    /// <summary>Reuses an existing handle for the same target so repeated selections stay stable.</summary>
    public CuaAppHandle GetOrAddApp(string title, string processName, int? monitorIndex)
    {
        foreach (var existing in _apps.Values)
        {
            if (string.Equals(existing.Title, title, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.ProcessName, processName, StringComparison.OrdinalIgnoreCase)
                && existing.MonitorIndex == monitorIndex)
            {
                return existing;
            }
        }

        return AddApp(title, processName, monitorIndex);
    }

    public CuaAppHandle? FindApp(string id) => _apps.GetValueOrDefault(id);

    public CuaWindowHandle GetOrAddWindow(CuaAppHandle app, long hwnd = 0, int processId = 0)
    {
        foreach (var existing in _windows.Values)
        {
            if (hwnd != 0 && existing.Hwnd == hwnd)
            {
                return existing;
            }

            if (string.Equals(existing.AppId, app.Id, StringComparison.Ordinal)
                && string.Equals(existing.Title, app.Title, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }
        }

        var handle = new CuaWindowHandle(
            NewId("win"),
            app.Id,
            app.Title,
            app.ProcessName,
            app.MonitorIndex,
            hwnd,
            processId);
        _windows[handle.Id] = handle;
        return handle;
    }

    public CuaWindowHandle? FindWindow(string id) => _windows.GetValueOrDefault(id);

    /// <summary>
    /// Records the latest observation. A new snapshot for the same app invalidates the older one, so
    /// element ids from a previous tree cannot be replayed against a stale frame.
    /// </summary>
    public CuaSnapshotHandle SetSnapshot(string? appId, string? windowId, string frameId, string title, string processName)
    {
        if (appId is not null)
        {
            foreach (var stale in _snapshots.Values.Where(s => s.AppId == appId).ToArray())
            {
                _snapshots.Remove(stale.Id);
            }
        }

        var handle = new CuaSnapshotHandle(NewId("snap"), appId, windowId, frameId, title, processName);
        _snapshots[handle.Id] = handle;
        return handle;
    }

    public CuaSnapshotHandle? LatestSnapshot(string? appId, string? windowId = null)
    {
        if (appId is null)
        {
            return _snapshots.Values.LastOrDefault();
        }

        return _snapshots.Values.LastOrDefault(s => s.AppId == appId || (windowId is not null && s.WindowId == windowId));
    }

    public CuaSnapshotHandle? FindSnapshot(string id) => _snapshots.GetValueOrDefault(id);
}

/// <summary>Process-wide store of per-session handle tables.</summary>
public sealed class CuaHandleStore
{
    private readonly ConcurrentDictionary<string, CuaSessionHandles> _sessions = new(StringComparer.Ordinal);

    public CuaSessionHandles For(string sessionId) =>
        _sessions.GetOrAdd(string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId, _ => new CuaSessionHandles());

    public void Release(string sessionId) =>
        _sessions.TryRemove(string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId, out _);
}
