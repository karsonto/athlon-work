namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Draws a short, non-interactive hint on the desktop just before Computer Use injects input, so the
/// user can see where the agent is about to act. Implemented by the host UI (an overlay window); the
/// Core layer only knows the coordinates.
/// </summary>
/// <remarks>
/// Every member must be safe to call from a background thread and must never block: the caller is a
/// tool invocation that is holding the Computer Use operation gate.
/// </remarks>
public interface ICuaActivityHighlighter
{
    /// <summary>False when the user turned the indicator off; callers can skip the work entirely.</summary>
    bool IsEnabled { get; }

    /// <summary>Pulses a ring at a point, used for pointer actions.</summary>
    void HighlightPoint(int x, int y, string? label = null);

    /// <summary>Outlines a rectangle, used when the target is a whole element or window.</summary>
    void HighlightRect(int x, int y, int width, int height, string? label = null);
}

/// <summary>
/// Emergency stop for pointer input.
///
/// A held pointer button or a misbehaving program can make the desktop hard to interrupt, so pointer
/// injection checks this gate first. The host flips it from the UI; the helper's prepare hook reads it
/// too, which is why the flag lives in Core rather than in either process's UI.
/// </summary>
public sealed class ComputerUsePointerGate
{
    private int _suspended;

    /// <summary>True when pointer input must be refused.</summary>
    public bool IsSuspended => Volatile.Read(ref _suspended) != 0;

    /// <summary>Blocks or re-allows pointer input. Returns the previous state.</summary>
    public bool SetSuspended(bool suspended)
    {
        var previous = Interlocked.Exchange(ref _suspended, suspended ? 1 : 0);
        return previous != 0;
    }
}
