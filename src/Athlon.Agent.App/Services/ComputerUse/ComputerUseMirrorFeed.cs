using System.Windows.Media;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Latest live mirror frame, handed from the capture thread to the UI without an encoder in between.
///
/// The snapshot path (<see cref="ComputerUseMonitorFeed"/>) deliberately goes through JPEG because
/// that is the picture the model receives — the preview then costs one decode and nothing more. A
/// mirror cannot afford that: 30 frames a second of encode + decode would burn the CPU the agent
/// needs for its own captures, and the visible latency of that round trip is exactly what made the
/// floating monitor feel late. Frames here are raw Bgra32, sized so a 1280-wide image is roughly
/// 3.7 MB — past the 85 KB large-object-heap threshold, so a bare <c>new byte[]</c> per frame would
/// allocate ~110 MB/s straight into the LOH. Buffers are therefore rented from this feed and given
/// back after the UI has copied them, which keeps the steady state allocation-free.
///
/// The feed owns one pending frame and one recyclable buffer. When the UI falls behind, the newest
/// frame is dropped instead of queued: a mirror that shows old pictures a second late is worse than
/// one that skips, and a queue would grow without bound during a UI stall.
/// </summary>
public sealed class ComputerUseMirrorFeed
{
    private readonly object _gate = new();
    private byte[]? _pending;
    private int _pendingWidth;
    private int _pendingHeight;
    private int _pendingStride;
    private long _pendingVersion;
    private byte[]? _recycle;
    private long _version;

    /// <summary>
    /// Raised on the capture thread after a frame was published. Subscribers must marshal to their
    /// own dispatcher; nothing here touches UI types.
    /// </summary>
    public event EventHandler? Updated;

    /// <summary>Version of the most recently published frame.</summary>
    public long Version
    {
        get
        {
            lock (_gate)
            {
                return _version;
            }
        }
    }

    /// <summary>
    /// Gets a buffer the capture thread can fill, reusing the one the UI handed back when it is
    /// the exact size this frame needs. The caller owns the result until it publishes or discards it.
    ///
    /// An exact match, not "large enough": the Graphics Capture path hands the buffer to
    /// <c>SoftwareBitmap.CopyToBuffer</c> as an <c>IBuffer</c>, and a buffer shorter or longer than
    /// the bitmap is not something that API is specified to accept. Oversized buffers are dropped
    /// rather than cached, which caps the steady state at one spare and costs one reallocation when
    /// the mirrored window is resized.
    /// </summary>
    public byte[] Rent(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        lock (_gate)
        {
            if (_recycle is { } reusable && reusable.Length == length)
            {
                _recycle = null;
                return reusable;
            }

            _recycle = null;
        }

        return new byte[length];
    }

    /// <summary>
    /// Publishes a filled buffer, taking ownership of it. Returns false when the previous frame has
    /// not been consumed yet, in which case the caller keeps ownership and should recycle it.
    /// </summary>
    public bool Publish(byte[] pixels, int width, int height, int stride)
    {
        ArgumentNullException.ThrowIfNull(pixels);

        lock (_gate)
        {
            if (_pending is not null)
            {
                return false;
            }

            _pending = pixels;
            _pendingWidth = width;
            _pendingHeight = height;
            _pendingStride = stride;
            _pendingVersion = ++_version;
        }

        Updated?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Takes the pending frame if it is newer than <paramref name="consumedVersion"/>. The buffer
    /// must be returned through <see cref="Recycle"/> once it has been copied.
    /// </summary>
    public bool TryConsume(ref long consumedVersion, out MirrorFrame frame)
    {
        lock (_gate)
        {
            if (_pending is null || _pendingVersion <= consumedVersion)
            {
                frame = default;
                return false;
            }

            frame = new MirrorFrame(_pending, _pendingWidth, _pendingHeight, _pendingStride, _pendingVersion);
            _pending = null;
            consumedVersion = frame.Version;
            return true;
        }
    }

    /// <summary>Returns a consumed buffer so the next frame can reuse it instead of allocating.</summary>
    public void Recycle(byte[]? pixels)
    {
        if (pixels is null)
        {
            return;
        }

        lock (_gate)
        {
            // Keep only one spare: more would just hold memory for a race that never happens.
            _recycle ??= pixels;
        }
    }

    /// <summary>Forgets the pending frame so a stopped mirror leaves no stale picture behind.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _pending = null;
            _pendingWidth = 0;
            _pendingHeight = 0;
            _pendingStride = 0;
        }
    }

    /// <summary>One raw Bgra32 frame.</summary>
    /// <param name="Pixels">Buffer owned by the receiver until it is recycled.</param>
    /// <param name="Width">Pixel width.</param>
    /// <param name="Height">Pixel height.</param>
    /// <param name="Stride">Bytes per row; always <c>Width * 4</c>.</param>
    /// <param name="Version">Publication order.</param>
    public readonly record struct MirrorFrame(byte[] Pixels, int Width, int Height, int Stride, long Version)
    {
        /// <summary>Pixel format every mirror frame is produced in.</summary>
        public static PixelFormat Format => PixelFormats.Bgra32;
    }
}
