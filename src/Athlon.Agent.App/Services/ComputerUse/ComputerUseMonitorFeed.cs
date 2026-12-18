using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Latest frame the agent captured, for the floating Computer Use monitor.
///
/// This is the "what is it doing right now" surface dsh calls application cast: the user watches the
/// same picture the model reasoned from, without spending a token on it. Frames are throttled and
/// published from the capture path, so the preview costs one decode per update and nothing when the
/// window is closed.
/// </summary>
public sealed class ComputerUseMonitorFeed
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(400);

    private readonly object _gate = new();
    private ImageSource? _current;
    private DateTimeOffset _lastPublished = DateTimeOffset.MinValue;

    /// <summary>Raised on a capture thread; subscribers must marshal to their own dispatcher.</summary>
    public event EventHandler? Updated;

    public ImageSource? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Publish(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (now - _lastPublished < MinimumInterval)
            {
                return;
            }

            _lastPublished = now;
        }

        if (Decode(imageBytes) is not { } frame)
        {
            return;
        }

        lock (_gate)
        {
            _current = frame;
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    private static ImageSource? Decode(byte[] imageBytes)
    {
        try
        {
            using var stream = new MemoryStream(imageBytes, writable: false);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return null;
            }

            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException or InvalidOperationException)
        {
            // A preview that cannot decode one frame must not break the capture that produced it.
            return null;
        }
    }
}
