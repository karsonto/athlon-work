using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.Workspace;

/// <summary>
/// LRU cache of per-session workspace pane bags. Displayed and pinned (running-turn) sessions
/// are retained; overflow evicts the oldest unpinned, non-displayed bag and disposes its Terminals.
/// </summary>
public sealed class SessionWorkspacePaneCache
{
    public const int DefaultCapacity = 4;

    private readonly Dictionary<string, SessionWorkspacePaneBag> _bags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pinned = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly TerminalSessionRegistry? _registry;
    private string? _displayedSessionId;

    public SessionWorkspacePaneCache(
        AppSettings? settings = null,
        TerminalSessionRegistry? registry = null,
        int? capacity = null)
    {
        _registry = registry;
        var configured = capacity
            ?? settings?.Ui.WorkspacePaneCacheCapacity
            ?? DefaultCapacity;
        _capacity = Math.Max(1, configured);
    }

    public string? DisplayedSessionId
    {
        get
        {
            lock (_gate)
            {
                return _displayedSessionId;
            }
        }
    }

    public SessionWorkspacePaneBag GetOrCreate(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        List<SessionWorkspacePaneBag>? evicted;
        SessionWorkspacePaneBag bag;
        lock (_gate)
        {
            if (!_bags.TryGetValue(sessionId, out bag!))
            {
                bag = new SessionWorkspacePaneBag(sessionId);
                _bags[sessionId] = bag;
                _lru.AddFirst(sessionId);
                evicted = EvictOverflowLocked();
            }
            else
            {
                TouchLocked(sessionId);
                evicted = null;
            }
        }

        DisposeAll(evicted);
        return bag;
    }

    public IReadOnlyList<SessionWorkspacePaneBag> SnapshotBags()
    {
        lock (_gate)
        {
            return _bags.Values.ToArray();
        }
    }

    public bool TryGet(string sessionId, out SessionWorkspacePaneBag? bag)
    {
        lock (_gate)
        {
            if (_bags.TryGetValue(sessionId, out bag))
            {
                TouchLocked(sessionId);
                return true;
            }
        }

        bag = null;
        return false;
    }

    public void SetDisplayed(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        List<SessionWorkspacePaneBag>? evicted;
        lock (_gate)
        {
            _displayedSessionId = sessionId;
            if (!_bags.ContainsKey(sessionId))
            {
                _bags[sessionId] = new SessionWorkspacePaneBag(sessionId);
                _lru.AddFirst(sessionId);
            }
            else
            {
                TouchLocked(sessionId);
            }

            evicted = EvictOverflowLocked();
        }

        DisposeAll(evicted);
    }

    public void SetPinned(string sessionId, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            if (pinned)
            {
                _pinned.Add(sessionId);
            }
            else
            {
                _pinned.Remove(sessionId);
            }
        }
    }

    public void Remove(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        SessionWorkspacePaneBag? bag = null;
        lock (_gate)
        {
            _pinned.Remove(sessionId);
            if (_bags.Remove(sessionId, out var found))
            {
                _lru.Remove(sessionId);
                bag = found;
            }

            if (string.Equals(_displayedSessionId, sessionId, StringComparison.Ordinal))
            {
                _displayedSessionId = null;
            }
        }

        bag?.DisposeContents(_registry);
    }

    private void TouchLocked(string sessionId)
    {
        _lru.Remove(sessionId);
        _lru.AddFirst(sessionId);
    }

    private List<SessionWorkspacePaneBag> EvictOverflowLocked()
    {
        List<SessionWorkspacePaneBag>? evicted = null;
        while (_bags.Count > _capacity)
        {
            // Never evict the MRU entry (just created / touched) — only older tails.
            var node = _lru.Last;
            while (node is not null && IsProtectedLocked(node.Value))
            {
                node = node.Previous;
            }

            if (node is null)
            {
                break;
            }

            _lru.Remove(node);
            if (_bags.Remove(node.Value, out var bag))
            {
                (evicted ??= []).Add(bag);
            }
        }

        return evicted ?? [];
    }

    private bool IsProtectedLocked(string sessionId)
    {
        if (sessionId == _lru.First?.Value
            || string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal)
            || _pinned.Contains(sessionId))
        {
            return true;
        }

        // Keep bags that still hold interactive Terminal/Browser tabs so switching back
        // restores the same ConPTY / browser tab strip instead of an empty pane.
        if (!_bags.TryGetValue(sessionId, out var bag))
        {
            return false;
        }

        foreach (var tab in bag.Tabs)
        {
            if (tab is TerminalWorkspaceTabViewModel terminal && !terminal.IsDisposed)
            {
                return true;
            }

            if (tab is BrowserWorkspaceTabViewModel)
            {
                return true;
            }
        }

        return false;
    }

    private void DisposeAll(List<SessionWorkspacePaneBag>? bags)
    {
        if (bags is null)
        {
            return;
        }

        foreach (var bag in bags)
        {
            bag.DisposeContents(_registry);
        }
    }
}
