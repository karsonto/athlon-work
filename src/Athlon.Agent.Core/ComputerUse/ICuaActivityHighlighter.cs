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

    /// <summary>Created by the first waiter; completing it releases everyone parked at the gate.</summary>
    private TaskCompletionSource? _resume;

    /// <summary>True when pointer input must be refused.</summary>
    public bool IsSuspended => Volatile.Read(ref _suspended) != 0;

    /// <summary>Blocks or re-allows pointer input. Returns the previous state.</summary>
    public bool SetSuspended(bool suspended)
    {
        var previous = Interlocked.Exchange(ref _suspended, suspended ? 1 : 0);
        if (!suspended)
        {
            ReleaseWaiters();
        }

        return previous != 0;
    }

    /// <summary>
    /// Waits until pointer input is allowed again.
    ///
    /// Pause means the user has taken the desktop back; it does not mean the run failed. Refusing
    /// the action made the model read a temporary handover as "this is not allowed" and re-plan the
    /// step — often into something worse. Parking here instead keeps the plan intact: the action
    /// simply happens after the user is done.
    ///
    /// The cancellation token is what turns "paused" into "stopped", so an Abort during a pause
    /// still ends the run instead of hanging on it.
    /// </summary>
    public Task WaitWhileSuspendedAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        if (!IsSuspended)
        {
            return Task.CompletedTask;
        }

        var resume = Volatile.Read(ref _resume);
        if (resume is null)
        {
            var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            resume = Interlocked.CompareExchange(ref _resume, created, null) ?? created;
        }

        return resume.Task.WaitAsync(cancellationToken);
    }

    private void ReleaseWaiters()
    {
        var waiting = Interlocked.Exchange(ref _resume, null);
        waiting?.TrySetResult();
    }
}
