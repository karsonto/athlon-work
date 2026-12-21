namespace Athlon.Agent.Core.ComputerUse;

/// <summary>Local verdict for the action that just ran. The planner does not re-judge these.</summary>
public static class ComputerUseStepStatus
{
    /// <summary>The target rectangle's pixels did not change. The action did not land visibly.</summary>
    public const string Unchanged = "unchanged";

    /// <summary>The screen moved and then settled. The attached frame is already the new picture.</summary>
    public const string Settled = "settled";
}

/// <summary>
/// When a new observe can return the frame already delivered.
///
/// A matching sparse signature inside <see cref="MaxUnchangedAge"/> means the desktop has not moved
/// since the last check, so another JPEG and another accessibility walk would only repeat the
/// previous snapshot. A different signature, a different target, or a check older than the window
/// takes a fresh capture.
/// </summary>
public static class ComputerUseFrameReuse
{
    public static readonly TimeSpan MaxUnchangedAge = TimeSpan.FromSeconds(30);

    public static bool ShouldReuse(
        ulong? capturedSignature,
        ulong? sampledSignature,
        DateTimeOffset verifiedAt,
        DateTimeOffset now)
    {
        if (capturedSignature is not ulong captured
            || sampledSignature is not ulong sampled
            || captured != sampled)
        {
            return false;
        }

        var age = now - verifiedAt;
        return age >= TimeSpan.Zero && age <= MaxUnchangedAge;
    }

    /// <summary>
    /// True when <paramref name="requested"/> names the same capture target as the stored frame.
    /// Two cursor-relative observes match. Two window observes match on hwnd when both have one,
    /// otherwise on title and process.
    /// </summary>
    public static bool SameTarget(
        ComputerUseObserveTarget? stored,
        long storedHwnd,
        ComputerUseObserveTarget? requested)
    {
        var storedWindow = storedHwnd != 0 || stored?.TargetsWindow == true;
        var requestedWindow = requested?.TargetsWindow == true;
        if (!storedWindow && !requestedWindow)
        {
            return true;
        }

        if (!storedWindow || !requestedWindow)
        {
            return false;
        }

        var requestedHwnd = requested?.WindowHandle ?? 0;
        if (storedHwnd != 0 && requestedHwnd != 0)
        {
            return storedHwnd == requestedHwnd;
        }

        return stored is not null
            && requested is not null
            && string.Equals(stored.WindowTitle ?? string.Empty, requested.WindowTitle ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                stored.WindowProcessName ?? string.Empty,
                requested.WindowProcessName ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
    }
}
