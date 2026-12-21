namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Names for how a frame's pixels were obtained.
///
/// The distinction is not cosmetic: a <c>desktop</c> frame shows whichever window is on top, so its
/// pixels may belong to another application even though the bounds say otherwise. Reporting the
/// source lets the caller (and the human reading the transcript) tell "I am looking at the target
/// window" apart from "I am looking at a room that happens to contain it".
/// </summary>
public static class ComputerUseCaptureSources
{
    /// <summary>Pixels rendered from the target window itself (Windows.Graphics.Capture or PrintWindow).</summary>
    public const string Window = "window";

    /// <summary>Pixels blitted from a rectangle of the screen, including anything drawn on top.</summary>
    public const string Desktop = "desktop";
}
