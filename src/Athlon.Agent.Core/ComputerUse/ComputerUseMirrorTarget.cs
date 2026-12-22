namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// What the floating Computer Use monitor should mirror right now: the window the agent last
/// observed, or the desktop rectangle it captured when no window was named.
///
/// The floating monitor used to repaint only when a fresh observe produced a fresh JPEG, so it stood
/// still for as long as the model was thinking. A mirror needs a target it can hold across those
/// gaps — this record is that target, published from the capture path so the mirror follows whatever
/// the agent is actually reasoning about instead of a window the user picked separately.
/// </summary>
/// <param name="WindowHandle">Native handle to mirror, or <c>0</c> for a desktop rectangle.</param>
/// <param name="Left">Physical desktop left edge of the last capture, used to pick the monitor.</param>
/// <param name="Top">Physical desktop top edge of the last capture.</param>
/// <param name="Width">Physical width of the last capture.</param>
/// <param name="Height">Physical height of the last capture.</param>
/// <param name="Version">Monotonic id; the mirror restarts only when the identity changes.</param>
public sealed record ComputerUseMirrorTarget(
    long WindowHandle,
    int Left,
    int Top,
    int Width,
    int Height,
    long Version)
{
    /// <summary>True when this target names a window rather than a desktop rectangle.</summary>
    public bool TargetsWindow => WindowHandle != 0;

    /// <summary>
    /// Identity of the thing being mirrored. Two observations of the same window differ in rect as
    /// soon as it moves, but a mirror bound to that window has nothing to restart — so only the
    /// window handle (or the absence of one) decides identity, never the geometry.
    /// </summary>
    public long Identity => WindowHandle;
}

/// <summary>
/// Thread-safe "what to mirror" slot shared by the capture path and the floating monitor.
///
/// The capture path runs on a worker thread and only ever publishes; the monitor subscribes and
/// restarts its pipeline when the identity changes. Publishes that keep the same identity are
/// recorded silently: a dragged window fires an update per observe, and tearing the mirror down on
/// each of those would flash the preview for as long as the drag lasts.
/// </summary>
public sealed class ComputerUseMirrorTargetStore
{
    private readonly object _gate = new();
    private ComputerUseMirrorTarget? _current;
    private long _version;

    /// <summary>The target to mirror, or null when the agent has not captured anything yet.</summary>
    public ComputerUseMirrorTarget? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// Raised after the target identity changed. Raised on the publishing (capture) thread, so
    /// subscribers must marshal before touching UI.
    /// </summary>
    public event EventHandler<ComputerUseMirrorTarget>? Changed;

    /// <summary>
    /// Records the region the agent just captured.
    /// </summary>
    /// <param name="windowHandle">Captured window handle, or <c>0</c> for a desktop rectangle.</param>
    /// <param name="left">Physical desktop left edge.</param>
    /// <param name="top">Physical desktop top edge.</param>
    /// <param name="width">Physical width.</param>
    /// <param name="height">Physical height.</param>
    public void Publish(long windowHandle, int left, int top, int width, int height)
    {
        ComputerUseMirrorTarget next;
        lock (_gate)
        {
            var previous = _current;
            if (previous is not null && previous.Identity == windowHandle)
            {
                // Same thing to mirror: refresh the geometry used to pick a fallback monitor, but do
                // not tell the monitor to restart, or every observe of a moving window would blink.
                _current = previous with { Left = left, Top = top, Width = width, Height = height };
                return;
            }

            next = new ComputerUseMirrorTarget(windowHandle, left, top, width, height, ++_version);
            _current = next;
        }

        Changed?.Invoke(this, next);
    }

    /// <summary>Drops the target; the mirror stops and the monitor falls back to the last snapshot.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_current is null)
            {
                return;
            }

            _current = null;
            _version++;
        }

        Changed?.Invoke(this, new ComputerUseMirrorTarget(0, 0, 0, 0, 0, _version));
    }
}
