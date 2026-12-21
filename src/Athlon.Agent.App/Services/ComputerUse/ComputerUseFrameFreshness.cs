namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Shared freshness rules for Computer Use observe → interact handoff.
/// Tuned for LLM latency between observation and the next tool call.
/// </summary>
internal static class ComputerUseFrameFreshness
{
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    internal static bool IsWithinAge(DateTimeOffset createdAt, DateTimeOffset now) =>
        now - createdAt <= MaxAge;

    internal static bool MatchesMonitor(
        int frameLeft,
        int frameTop,
        int frameWidth,
        int frameHeight,
        int currentLeft,
        int currentTop,
        int currentWidth,
        int currentHeight) =>
        frameLeft == currentLeft
        && frameTop == currentTop
        && frameWidth == currentWidth
        && frameHeight == currentHeight;

    internal static bool MatchesForegroundProcess(string? expected, string? actual) =>
        string.Equals(
            expected ?? string.Empty,
            actual ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the observation still describes the window that is in front.
    ///
    /// An observation that recorded no foreground window at all — handle 0 and no process name —
    /// carries no information to contradict, so it must not be treated as a change. Doing so turned
    /// an ordinary click into "the foreground window changed since observation": the frame was taken
    /// while the desktop was in front, the target was then brought forward, and the click was
    /// rejected on a comparison that had nothing to compare. Missing evidence is not evidence of a
    /// change; only two comparable identities that disagree count as one.
    /// </summary>
    internal static bool MatchesForegroundWindow(
        nint expectedHandle,
        nint actualHandle,
        string? expectedProcess,
        string? actualProcess)
    {
        if (expectedHandle == 0 && string.IsNullOrWhiteSpace(expectedProcess))
        {
            // Nothing was observed, so nothing can have changed. The click still lands where the
            // caller asked; the monitor and coordinate gates remain the guards that matter.
            return true;
        }

        if (expectedHandle != 0 && actualHandle != 0)
        {
            return expectedHandle == actualHandle
                   && (string.IsNullOrWhiteSpace(expectedProcess)
                       || string.IsNullOrWhiteSpace(actualProcess)
                       || MatchesForegroundProcess(expectedProcess, actualProcess));
        }

        return !string.IsNullOrWhiteSpace(expectedProcess)
               && !string.IsNullOrWhiteSpace(actualProcess)
               && MatchesForegroundProcess(expectedProcess, actualProcess);
    }

    internal static bool ContainsPoint(
        int left,
        int top,
        int width,
        int height,
        int x,
        int y) =>
        x >= left && y >= top && x < left + width && y < top + height;

    /// <summary>
    /// Window- and monitor-targeted observations deliberately capture something other than the
    /// cursor monitor, and a window-scoped frame often belongs to a background window. Comparing
    /// those frames against the cursor-derived defaults would reject every targeted frame, so the
    /// monitor/foreground freshness gates only apply to cursor-relative observations.
    /// </summary>
    internal static bool RequiresCursorRelativeGates(bool isTargetedObservation) => !isTargetedObservation;
}
