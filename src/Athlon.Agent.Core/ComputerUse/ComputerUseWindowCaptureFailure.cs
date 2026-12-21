namespace Athlon.Agent.Core.ComputerUse;

/// <summary>Why a window could not be rendered, as much as the backend could tell.</summary>
public enum ComputerUseWindowCaptureCause
{
    /// <summary>The window has no composited frames because it is minimized.</summary>
    Minimized,

    /// <summary>The window reported a zero-sized frame, usually mid-restore or hidden.</summary>
    EmptyFrame,

    /// <summary>The compositor produced no frame within the deadline (fully occluded, or unshareable).</summary>
    NoFrameArrived,

    /// <summary>No capture route works on this machine for this window.</summary>
    Unsupported,

    /// <summary>Unclassified failure; the raw reason is all there is.</summary>
    Unknown,

    /// <summary>
    /// The capture helper does not implement the requested method, which means the running helper
    /// binary and the host were built from different revisions.
    ///
    /// This is a deployment fault, not a property of the window. Without its own cause it fell into
    /// <see cref="EmptyFrame"/> — the helper's wrapper text contains "returned no pixels" — so the
    /// model was told the window was "mid-restore or hidden" and told to wait and retry, which no
    /// amount of waiting can fix. Session logs show that exact loop.
    ///
    /// Declared last on purpose: <see cref="Unknown"/> keeps its existing numeric value, so anything
    /// already persisting these causes (logs, telemetry) does not shift meaning under it.
    /// </summary>
    HelperProtocolMismatch
}

/// <summary>
/// Classifies a capture failure string and picks the next step that follows from it.
///
/// The host used to answer every failure with one sentence — "raise or un-minimize the window, or
/// capture the monitor instead". A minimized window and a compositor that never produced a frame call
/// for different responses, and a caller told the same thing after every attempt simply reissues the
/// same arguments. Session logs show exactly that: identical fingerprints retried until the run gave
/// up. Separating the cause is what turns a dead end into one corrective action.
/// </summary>
public static class ComputerUseWindowCaptureFailure
{
    public static ComputerUseWindowCaptureCause Classify(string? reason)
    {
        var text = reason ?? string.Empty;

        // Checked before every other rule: the helper's own wrapper text says "the window returned no
        // pixels", which the EmptyFrame rule below matches, so ordering this after it would keep
        // reporting a version mismatch as a window that is merely mid-restore.
        if (text.Contains("unknown_method", StringComparison.OrdinalIgnoreCase)
            || text.Contains("is not handled by this helper", StringComparison.OrdinalIgnoreCase))
        {
            return ComputerUseWindowCaptureCause.HelperProtocolMismatch;
        }

        if (text.Contains("minimized", StringComparison.OrdinalIgnoreCase))
        {
            return ComputerUseWindowCaptureCause.Minimized;
        }

        if (text.Contains("no usable size", StringComparison.OrdinalIgnoreCase)
            || text.Contains("no usable capture size", StringComparison.OrdinalIgnoreCase)
            || text.Contains("returned no pixels", StringComparison.OrdinalIgnoreCase)
            || text.Contains("no image data", StringComparison.OrdinalIgnoreCase)
            || text.Contains("empty image", StringComparison.OrdinalIgnoreCase))
        {
            return ComputerUseWindowCaptureCause.EmptyFrame;
        }

        if (text.Contains("arrived before the deadline", StringComparison.OrdinalIgnoreCase))
        {
            return ComputerUseWindowCaptureCause.NoFrameArrived;
        }

        if (text.Contains("unsupported on this system", StringComparison.OrdinalIgnoreCase)
            && text.Contains("print-window", StringComparison.OrdinalIgnoreCase))
        {
            return ComputerUseWindowCaptureCause.Unsupported;
        }

        return ComputerUseWindowCaptureCause.Unknown;
    }

    /// <summary>
    /// Guidance for <paramref name="title"/>, named after the classified cause. Every branch ends in
    /// an action the caller can take instead of repeating the request that just failed.
    /// </summary>
    public static string Describe(string title, ComputerUseWindowCaptureCause cause) =>
        cause switch
        {
            ComputerUseWindowCaptureCause.Minimized =>
                $"'{title}' is minimized, so it has no composited frames to read. "
                + "Restore the window (activate or show it), then observe again. "
                + "Repeating the same target while it stays minimized cannot succeed.",

            ComputerUseWindowCaptureCause.HelperProtocolMismatch =>
                $"'{title}' could not be rendered because the Computer Use helper does not implement "
                + "window capture; the running helper binary and the agent were built from different "
                + "revisions. Retrying the same target cannot succeed. Either capture the monitor "
                + "instead, or rebuild so that Athlon.Agent.CuaHelper is shipped alongside the app.",
 
            ComputerUseWindowCaptureCause.EmptyFrame =>
                $"'{title}' reported a zero-sized frame, which usually means it is mid-restore or "
                + "hidden. Wait briefly and observe again, or restore the window first.",

            ComputerUseWindowCaptureCause.NoFrameArrived =>
                $"'{title}' is running but produced no composited frame in time, which happens when "
                + "it is fully occluded or uses a surface the compositor will not share. "
                + "Capture the monitor instead, or move the window into view and retry.",

            ComputerUseWindowCaptureCause.Unsupported =>
                $"'{title}' cannot be rendered on this machine through any available route. "
                + "Capture the monitor instead — its pixels describe the desktop, not the window.",

            _ =>
                $"'{title}' could not be rendered. Capture the monitor instead, or set "
                + "AllowDesktopFallbackForWindowTargets to accept a desktop capture whose pixels may "
                + "belong to another window."
        };
}
