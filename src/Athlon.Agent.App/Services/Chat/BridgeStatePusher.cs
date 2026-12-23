using System.Windows.Threading;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Debounced UI-thread statePatch publisher shared by React bridge handlers.
/// </summary>
internal sealed class BridgeStatePusher
{
    private readonly string _topic;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly Func<object> _buildSnapshot;
    private readonly Dispatcher _dispatcher;

    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public BridgeStatePusher(
        string topic,
        Func<string, Task> postJson,
        Func<bool> isReady,
        Func<object> buildSnapshot,
        Dispatcher dispatcher)
    {
        _topic = topic;
        _postJson = postJson;
        _isReady = isReady;
        _buildSnapshot = buildSnapshot;
        _dispatcher = dispatcher;
    }

    public void Schedule()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        // Normal, not Background: this publisher is how a button click becomes visible state in
        // the React shell. Background runs only after every pending input/render/bind item, so a
        // busy UI thread starved the statePatch and the click looked like it was ignored for
        // seconds. Normal keeps the coalescing (still one push per burst) without the starvation.
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var snapshot = _buildSnapshot();
            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch(_topic, version, snapshot));
        }));
    }

    public void Dispose() => _disposed = true;
}
