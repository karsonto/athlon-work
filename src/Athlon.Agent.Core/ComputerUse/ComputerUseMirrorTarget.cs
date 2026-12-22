namespace Athlon.Agent.Core.ComputerUse;

/// <summary>What kind of thing a mirror target names.</summary>
public enum ComputerUseMirrorTargetKind
{
    /// <summary>Nothing to mirror, or the target could not be resolved into anything showable.</summary>
    None = 0,

    /// <summary>One window, addressed by its native handle.</summary>
    Window = 1,

    /// <summary>A whole display, named explicitly by <c>monitor_index</c>.</summary>
    Monitor = 2
}

/// <summary>
/// What the floating Computer Use monitor should mirror right now: the window the agent last
/// observed, or the desktop rectangle it captured when no window was named.
///
/// The floating monitor used to repaint only when a fresh observe produced a fresh JPEG, so it stood
/// still for as long as the model was thinking. A mirror needs a target it can hold across those
/// gaps — this record is that target, published from the capture path so the mirror follows whatever
/// the agent is actually reasoning about instead of a window the user picked separately.
///
/// <para>
/// <see cref="Kind"/> exists because a zero handle is ambiguous. A cursor-monitor capture and a
/// window capture that fell back to the desktop both report no handle, yet only the first is a
/// legitimate display target. Treating the fallback as a monitor is exactly how a failed CEF window
/// capture turned into a live 30 fps mirror of Athlon's own shell.
/// </para>
/// </summary>
/// <param name="WindowHandle">Native handle to mirror, or <c>0</c> for a desktop rectangle.</param>
/// <param name="Left">Physical desktop left edge of the last capture, used to pick the monitor.</param>
/// <param name="Top">Physical desktop top edge of the last capture.</param>
/// <param name="Width">Physical width of the last capture.</param>
/// <param name="Height">Physical height of the last capture.</param>
/// <param name="Kind">Whether this names a window, a display, or nothing mirrorable.</param>
/// <param name="UnavailableReason">Why the requested target cannot be mirrored, when it cannot.</param>
/// <param name="Version">Monotonic id; the mirror restarts only when the identity changes.</param>
public sealed record ComputerUseMirrorTarget(
    long WindowHandle,
    int Left,
    int Top,
    int Width,
    int Height,
    long Version,
    ComputerUseMirrorTargetKind Kind = ComputerUseMirrorTargetKind.None,
    string? UnavailableReason = null)
{
    /// <summary>True when this target names a window rather than a desktop rectangle.</summary>
    public bool TargetsWindow => Kind == ComputerUseMirrorTargetKind.Window && WindowHandle != 0;

    /// <summary>True when there is anything at all to mirror.</summary>
    public bool IsMirrorable => Kind != ComputerUseMirrorTargetKind.None;

    /// <summary>
    /// Identity of the thing being mirrored. Two observations of the same window differ in rect as
    /// soon as it moves, but a mirror bound to that window has nothing to restart — so only the
    /// window handle (or the absence of one) decides identity, never the geometry. The kind is part
    /// of the identity so that a display target never collapses onto an unresolved window.
    /// </summary>
    public long Identity => Kind switch
    {
        ComputerUseMirrorTargetKind.Window => WindowHandle,
        ComputerUseMirrorTargetKind.Monitor => MonitorIdentity,
        _ => UnresolvedIdentity
    };

    private const long UnresolvedIdentity = 0;

    private const long MonitorIdentity = -1;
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
    /// <param name="kind">
    /// What the capture resolved to. Callers must pass <see cref="ComputerUseMirrorTargetKind.None"/>
    /// when a window was requested and could not be rendered — the capture path may still have
    /// produced a desktop rectangle in that case, and mirroring it would show whichever window
    /// happens to be on top (usually Athlon's own shell) as if it were the target.
    /// </param>
    /// <param name="unavailableReason">Why the window could not be rendered; shown in the monitor.</param>
    public void Publish(
        long windowHandle,
        int left,
        int top,
        int width,
        int height,
        ComputerUseMirrorTargetKind kind,
        string? unavailableReason = null)
    {
        ComputerUseMirrorTarget next;
        var resolved = kind == ComputerUseMirrorTargetKind.Window && windowHandle == 0
            ? ComputerUseMirrorTargetKind.None
            : kind;

        lock (_gate)
        {
            var previous = _current;
            var identity = new ComputerUseMirrorTarget(
                windowHandle, left, top, width, height, 0, resolved).Identity;

            if (previous is not null
                && previous.Identity == identity
                && string.Equals(previous.UnavailableReason, unavailableReason, StringComparison.Ordinal))
            {
                // Same thing to mirror: refresh the geometry used to pick a fallback monitor, but do
                // not tell the monitor to restart, or every observe of a moving window would blink.
                _current = previous with { Left = left, Top = top, Width = width, Height = height };
                return;
            }

            // An unresolved window must not inherit the previous window's handle: the monitor would
            // keep mirroring a stale target and label it live.
            var handle = resolved == ComputerUseMirrorTargetKind.None ? 0 : windowHandle;
            next = new ComputerUseMirrorTarget(
                handle,
                left,
                top,
                width,
                height,
                ++_version,
                resolved,
                unavailableReason);
            _current = next;
        }

        Changed?.Invoke(this, next);
    }

    /// <summary>
    /// Drops the target; the mirror stops and the monitor falls back to the last snapshot.
    /// </summary>
    /// <param name="reason">Optional explanation surfaced next to the frozen picture.</param>
    public void Clear(string? reason = null)
    {
        ComputerUseMirrorTarget next;
        lock (_gate)
        {
            if (_current is null && reason is null)
            {
                return;
            }

            _current = null;
            next = new ComputerUseMirrorTarget(
                0, 0, 0, 0, 0, ++_version, ComputerUseMirrorTargetKind.None, reason);
        }

        Changed?.Invoke(this, next);
    }
}
