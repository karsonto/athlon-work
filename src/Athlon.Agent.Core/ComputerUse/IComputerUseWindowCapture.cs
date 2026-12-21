namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// One window's own pixels, taken without raising, focusing or resizing it.
///
/// <see cref="Left"/>/<see cref="Top"/>/<see cref="Width"/>/<see cref="Height"/> are physical desktop
/// pixels, so image coordinates map to the same frame geometry a desktop capture would report.
/// </summary>
public sealed record ComputerUseWindowCaptureResult(
    byte[] ImageBytes,
    string MimeType,
    int PixelWidth,
    int PixelHeight,
    int Left,
    int Top,
    int Width,
    int Height);

/// <summary>
/// Captures a window's composited content instead of a desktop rectangle.
///
/// A desktop capture shows whatever window is on top, which is why the Computer Use preview used to
/// show the agent shell instead of the application being operated; the old workaround — raising the
/// target window — took the user's focus and covered their work. Implementations render the window
/// itself, so the preview and the model both see the operated application while it stays behind.
/// </summary>
public interface IComputerUseWindowCapture
{
    /// <summary>False when no window-capture implementation is available on this machine.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Why the most recent <see cref="CaptureAsync"/> returned null, in the backend's own words.
    ///
    /// Null means "no attempt has failed since the last one". Callers surface this to the model
    /// instead of a generic failure sentence, so a minimized window and a compositor that produced
    /// no frame read as two different situations rather than one dead end worth retrying.
    /// </summary>
    string? LastFailureReason => null;

    /// <summary>Captures one window, or returns null when the window cannot be rendered.</summary>
    Task<ComputerUseWindowCaptureResult?> CaptureAsync(
        nint windowHandle,
        CancellationToken cancellationToken = default);
}
