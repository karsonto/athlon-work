namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Names for the coordinate space a frame's pixels are described in.
///
/// The space used to be implicit, and it changed between observation and the post-action frame: an
/// observation of a window reported that window's rectangle, then the frame after the click reported
/// the whole virtual desktop. The model kept using image coordinates it already had, and they meant
/// something different — so the run clicked into another window while the tool said "succeeded".
/// Naming the space on every frame is what lets the caller notice instead of guessing.
/// </summary>
public static class ComputerUseCoordinateSpaces
{
    /// <summary>Pixels are relative to the window rect in <c>bounds</c>.</summary>
    public const string WindowPixels = "window-pixels";

    /// <summary>Pixels are relative to one monitor's rect.</summary>
    public const string MonitorPixels = "monitor-pixels";

    /// <summary>Pixels are relative to the whole virtual desktop.</summary>
    public const string DesktopPixels = "desktop-pixels";

    /// <summary>
    /// Describes the space for an observation made with <paramref name="target"/>: a window target
    /// yields window pixels, a monitor target monitor pixels, and no target means the cursor monitor.
    /// </summary>
    public static string Describe(ComputerUseObserveTarget? target) =>
        target switch
        {
            null => MonitorPixels,
            { WindowTitle: { Length: > 0 } } => WindowPixels,
            { MonitorIndex: not null } => MonitorPixels,
            _ => MonitorPixels
        };

    /// <summary>
    /// True when two frames can be compared and acted on with the same image coordinates. A caller
    /// that sees different spaces must re-observe instead of reusing coordinates.
    /// </summary>
    public static bool IsCompatible(string? left, string? right) =>
        string.IsNullOrEmpty(left)
        || string.IsNullOrEmpty(right)
        || string.Equals(left, right, StringComparison.Ordinal);
}
