using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Athlon.Agent.Core.ComputerUse;
using Wd3d = global::Windows.Graphics.DirectX.Direct3D11;
using Wdx = global::Windows.Graphics.DirectX;
using Wgc = global::Windows.Graphics.Capture;
using Wg = global::Windows.Graphics;
using Wimg = global::Windows.Graphics.Imaging;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>What the mirror is currently doing, for the floating monitor's status badge.</summary>
public enum ComputerUseMirrorMode
{
    /// <summary>No target yet — the agent has not captured anything to follow.</summary>
    Idle = 0,

    /// <summary>Live Windows Graphics Capture of one window.</summary>
    Window = 1,

    /// <summary>Live Windows Graphics Capture of one display.</summary>
    Monitor = 2,

    /// <summary>Low-rate desktop polling of a display target, when Graphics Capture is unavailable.</summary>
    DesktopPolling = 3,

    /// <summary>
    /// The target cannot be captured as itself. Nothing is published, so the monitor keeps its last
    /// correct picture instead of showing a desktop rectangle labelled as the target window.
    /// </summary>
    Unavailable = 4
}

/// <summary>
/// Continuous, real-time mirror of whatever the agent is looking at, for the floating Computer Use
/// monitor.
///
/// The monitor used to repaint only when a fresh observe produced a fresh JPEG, which meant it stood
/// still for the whole time the model was thinking — the picture was never late, it simply was not
/// being taken. Making it live needs three things this class supplies and the snapshot path cannot:
///
/// <list type="number">
/// <item>One long-lived capture session per target instead of a device, item, frame pool and session
/// built from scratch for every frame. Graphics Capture delivers frames from its own event at the
/// compositor's pace, so no polling loop and no "wait up to 500 ms for the first frame" is involved.</item>
/// <item>Raw Bgra32 pixels straight from the frame surface. The snapshot path runs PNG encode, PNG
/// decode, downscale, JPEG encode and JPEG decode before anything is visible; a mirror that did the
/// same at 30 fps would cost more CPU than the agent's own captures put together.</item>
/// <item>Its own thread and its own frame slot. Capture must never queue behind the UI thread, and a
/// mirror that falls behind must show the newest frame rather than a backlog of old ones.</item>
/// </list>
///
/// The session follows <see cref="ComputerUseMirrorTargetStore"/>: when the agent observes a
/// different window the pipeline is torn down and rebuilt, and when the window goes away the mirror
/// falls back to polling the desktop rectangle so the preview degrades instead of freezing.
/// </summary>
public sealed class ComputerUseMirror : IDisposable
{
    /// <summary>
    /// Longest edge of a mirrored frame. The preview is at most a few hundred pixels wide, but it can
    /// be zoomed to 6x, and 30 fps of full-resolution Bgra32 would move 250 MB/s through the UI
    /// thread. 1280 keeps the zoomed picture legible at roughly 110 MB/s.
    /// </summary>
    public const int MaxLongestEdge = 1280;

    /// <summary>Shows the injected pointer: the agent's own clicks are otherwise invisible in the mirror.</summary>
    public const bool ShowCursor = true;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan FallbackInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Grace period for the first Graphics Capture frame before falling back to polling.</summary>
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(3);

    private readonly ComputerUseMirrorTargetStore _targets;
    private readonly object _gate = new();

    private Thread? _worker;
    private Thread? _stoppingWorker;
    private CancellationTokenSource? _lifetime;
    private bool _disposed;
    private bool _restartAfterStop;

    /// <summary>Bumped on every target identity change; a session whose generation is stale exits.</summary>
    private int _generation;

    /// <summary>
    /// Set once the current session has delivered a frame. Deliberately not a freshness timer:
    /// Graphics Capture only delivers when something changes, so a still window legitimately stops
    /// producing frames within a second, and treating that as "not live" would drop the preview back
    /// to the older, lower-resolution snapshot the moment the user stopped moving their mouse.
    /// </summary>
    private int _sessionHasFrame;

    private volatile bool _stopRequested;
    private int _mode;

    /// <summary>
    /// Why the current target cannot be mirrored, when it cannot. Null while the mirror is healthy or
    /// idle, so the monitor can distinguish "nothing to mirror yet" from "this window refuses".
    /// </summary>
    private volatile string? _unavailableReason;

    public ComputerUseMirror(ComputerUseMirrorTargetStore targets, ComputerUseMirrorFeed feed)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        Feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _targets.Changed += OnTargetChanged;
    }

    /// <summary>Frames for the monitor to paint. Shared so the window needs no per-frame allocation.</summary>
    public ComputerUseMirrorFeed Feed { get; }

    /// <summary>Raised when <see cref="Mode"/> or the frame-producing state changes.</summary>
    public event EventHandler? Changed;

    /// <summary>True while a capture thread is following a target.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _worker is not null;
            }
        }
    }

    /// <summary>The mode the capture thread last entered.</summary>
    public ComputerUseMirrorMode Mode => (ComputerUseMirrorMode)Volatile.Read(ref _mode);

    /// <summary>Why the current target is not mirrorable, or null when it is (or nothing is).</summary>
    public string? UnavailableReason => Volatile.Read(ref _unavailableReason);

    /// <summary>
    /// True while the mirror has a picture of its own to show. The monitor uses this to decide
    /// whether to keep its live bitmap or repaint the last snapshot the agent reasoned from.
    /// </summary>
    public bool IsProducingFrames
        => Volatile.Read(ref _sessionHasFrame) != 0 && IsRunning;

    /// <summary>
    /// Starts following the current target. Idempotent: the monitor calls this whenever it becomes
    /// visible, and a second call while already running is a no-op. If a previous stop is still
    /// joining the capture thread, start again once that thread has exited.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_stoppingWorker is not null)
            {
                _restartAfterStop = true;
                return;
            }

            if (_worker is not null)
            {
                return;
            }

            StartWorkerLocked();
        }
    }

    /// <summary>
    /// Stops following the target and drops the pending frame.
    /// Join runs off the UI thread so closing the monitor cannot freeze the shell.
    /// </summary>
    public void Stop()
    {
        Thread? worker;
        CancellationTokenSource? lifetime;
        lock (_gate)
        {
            worker = _worker;
            lifetime = _lifetime;
            // A second Stop while the first join is still running must not cancel a Start that
            // arrived in between and asked to resume after the capture thread exits.
            if (worker is not null || _stoppingWorker is null)
            {
                _restartAfterStop = false;
                _worker = null;
                _lifetime = null;
                _stopRequested = true;
                if (worker is not null)
                {
                    _stoppingWorker = worker;
                }
            }
        }

        if (worker is null)
        {
            Feed.Reset();
            Interlocked.Exchange(ref _sessionHasFrame, 0);
            return;
        }

        try
        {
            lifetime?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already torn down.
        }

        // Join rather than abandon the thread: a still-running session would keep a Graphics Capture
        // session (and its yellow capture border) alive over the target window after the monitor closed.
        // Never Join on the WPF dispatcher: a stuck capture callback would otherwise freeze every click.
        if (IsOnUiThread())
        {
            ThreadPool.QueueUserWorkItem(_ => FinishStop(worker, lifetime));
            return;
        }

        FinishStop(worker, lifetime);
    }

    private void StartWorkerLocked()
    {
        _stopRequested = false;
        _lifetime = new CancellationTokenSource();
        var token = _lifetime.Token;
        _worker = new Thread(() => WorkerLoop(token))
        {
            IsBackground = true,
            // Below normal: a mirror must never compete with the capture the model waits on.
            Priority = ThreadPriority.BelowNormal,
            Name = "ComputerUseMirror"
        };
        _worker.Start();
    }

    private void FinishStop(Thread worker, CancellationTokenSource? lifetime)
    {
        // Keep joining until the capture thread is gone. Abandoning it after a timeout left a
        // Graphics Capture session alive over a preview HWND that had already been destroyed.
        while (!worker.Join(TimeSpan.FromSeconds(2)))
        {
        }

        // Only release the token source once the thread is gone. Disposing it under a thread that is
        // still inside WaitHandle.WaitOne turns every remaining wait into ObjectDisposedException,
        // which the worker would read as a capture failure and retry in a loop.
        lifetime?.Dispose();

        Feed.Reset();
        Interlocked.Exchange(ref _sessionHasFrame, 0);
        SetMode(ComputerUseMirrorMode.Idle);

        var restart = false;
        lock (_gate)
        {
            if (ReferenceEquals(_stoppingWorker, worker))
            {
                _stoppingWorker = null;
            }

            restart = _restartAfterStop && !_disposed && _worker is null && _stoppingWorker is null;
            _restartAfterStop = false;
            if (restart)
            {
                StartWorkerLocked();
            }
        }
    }

    private static bool IsOnUiThread()
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher is not null && dispatcher.CheckAccess();
    }

    private void OnTargetChanged(object? sender, ComputerUseMirrorTarget target)
    {
        Interlocked.Increment(ref _generation);
        NotifyChanged();
    }

    private void WorkerLoop(CancellationToken token)
    {
        // Stop cancels the waits inside the loop, which surfaces as OperationCanceledException.
        // Left uncaught on this background thread it became an AppDomain unhandled exception and
        // crashed the whole shell shortly after the monitor closed.
        try
        {
            WorkerLoopCore(token);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown: Stop cancelled a wait inside the loop.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"[ComputerUseMirror] worker stopped: {ex.Message}");
        }
        finally
        {
            SetMode(ComputerUseMirrorMode.Idle);
        }
    }

    private void WorkerLoopCore(CancellationToken token)
    {
        while (!_stopRequested && !token.IsCancellationRequested)
        {
            var target = _targets.Current;
            if (target is null)
            {
                SetMode(ComputerUseMirrorMode.Idle);
                Wait(token, PollInterval);
                continue;
            }

            // A nameable target that could not be captured as itself. Mirroring the desktop instead
            // would show whichever window is on top — normally Athlon's own shell — and present it as
            // the application the agent is operating. Freezing on the last correct picture and
            // saying why is the only honest option.
            if (!target.IsMirrorable)
            {
                SetUnavailable(target.UnavailableReason);
                Wait(token, PollInterval);
                continue;
            }

            var generation = Volatile.Read(ref _generation);
            SetMode(target.TargetsWindow ? ComputerUseMirrorMode.Window : ComputerUseMirrorMode.Monitor);

            try
            {
                if (Wgc.GraphicsCaptureSession.IsSupported())
                {
                    RunGraphicsCapture(target, generation, token);
                }
                else if (!target.TargetsWindow)
                {
                    // No Graphics Capture at all, but the target really is a display, so a slow BitBlt
                    // of that display is still the right picture.
                    RunDesktopPolling(target, generation, token);
                }
                else
                {
                    SetUnavailable("Windows Graphics Capture is not available on this system.");
                }
            }
            catch (OperationCanceledException)
            {
                // Only Stop cancels, and Wait reports a token source that was disposed underneath it
                // the same way, so there is nothing here to distinguish.
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_stopRequested || token.IsCancellationRequested)
                {
                    break;
                }

                // Graphics Capture refused this target — a closed handle, a driver reset, or a
                // DirectComposition-hosted client (Chromium/CEF office suites) that never produces a
                // composited frame. That is precisely the case the old desktop fallback corrupted: it
                // returned a live picture of whatever window sat on top and the monitor showed it as
                // the target. For a window target, stop and say so; only a display target may degrade
                // to polling, because there the rectangle is the target.
                Debug.WriteLine($"[ComputerUseMirror] capture refused target: {ex.Message}");
                if (target.TargetsWindow)
                {
                    SetUnavailable(ex.Message);
                    continue;
                }

                try
                {
                    RunDesktopPolling(target, generation, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            // A stale generation means the target changed and the outer loop should rebuild at once.
            if (Volatile.Read(ref _generation) == generation)
            {
                Wait(token, PollInterval);
            }
        }

        SetMode(ComputerUseMirrorMode.Idle);
    }

    /// <summary>
    /// One Graphics Capture session for one target. Returns when the target changed or the mirror
    /// stopped; the caller rebuilds.
    /// </summary>
    private void RunGraphicsCapture(ComputerUseMirrorTarget target, int generation, CancellationToken token)
    {
        // Only a real window target can be "gone or minimized"; a display target carries no handle and
        // must not be rejected by a check meant for windows.
        if (target.TargetsWindow
            && (!IsWindow(new IntPtr(target.WindowHandle))
                || IsIconic(new IntPtr(target.WindowHandle))))
        {
            throw new InvalidOperationException("The mirrored window is gone or minimized.");
        }

        using var device = CreateCaptureDevice();
        var item = CreateItem(target);

        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("The mirrored target has no usable size.");
        }

        var fitted = ComputerUseScreenshotSizing.FitWithin(size.Width, size.Height, MaxLongestEdge);
        var poolWidth = fitted.Width;
        var poolHeight = fitted.Height;

        // Every session starts cold: a frame count of zero is what the first-frame watchdog below
        // reads, so carrying the previous session's value over would hide a session that never starts.
        Interlocked.Exchange(ref _sessionHasFrame, 0);

        using var framePool = Wgc.Direct3D11CaptureFramePool.CreateFreeThreaded(
            device,
            Wdx.DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            new Wg.SizeInt32 { Width = poolWidth, Height = poolHeight });

        using var session = framePool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = ShowCursor;

        // Set once the handler is unsubscribed, so a frame already in flight cannot touch a disposed
        // pool or a recycled buffer after the session is gone. inFlight counts callbacks that have
        // entered, including ones that observe closed and return, so teardown can wait them out.
        var closed = 0;
        var inFlight = 0;

        void OnFrameArrived(Wgc.Direct3D11CaptureFramePool sender, object args)
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                if (Volatile.Read(ref closed) != 0)
                {
                    return;
                }

                using var frame = sender.TryGetNextFrame();
                if (frame is null)
                {
                    return;
                }

                var content = frame.ContentSize;
                if (content.Width <= 0 || content.Height <= 0)
                {
                    return;
                }

                if (content.Width != poolWidth || content.Height != poolHeight)
                {
                    // A resize. The pool was sized from the old dimensions, so every later frame would
                    // arrive at the wrong shape; rebuild it from the item's current size.
                    var current = item.Size;
                    if (current.Width > 0 && current.Height > 0)
                    {
                        var next = ComputerUseScreenshotSizing.FitWithin(
                            current.Width,
                            current.Height,
                            MaxLongestEdge);
                        if (next.Width != poolWidth || next.Height != poolHeight)
                        {
                            poolWidth = next.Width;
                            poolHeight = next.Height;
                            sender.Recreate(
                                device,
                                Wdx.DirectXPixelFormat.B8G8R8A8UIntNormalized,
                                2,
                                new Wg.SizeInt32 { Width = poolWidth, Height = poolHeight });
                        }
                    }

                    return;
                }

                PublishSurface(frame.Surface, content.Width, content.Height);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A dropped frame is not a broken mirror; the next one is 33 ms away.
                Debug.WriteLine($"[ComputerUseMirror] frame dropped: {ex.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        framePool.FrameArrived += OnFrameArrived;
        session.StartCapture();

        try
        {
            var started = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && Volatile.Read(ref _generation) == generation)
            {
                if (started.Elapsed > FirstFrameTimeout && Volatile.Read(ref _sessionHasFrame) == 0)
                {
                    throw new InvalidOperationException("No capture frame arrived before the deadline.");
                }

                Wait(token, PollInterval);
            }
        }
        finally
        {
            Volatile.Write(ref closed, 1);
            framePool.FrameArrived -= OnFrameArrived;
            // Join on the worker only waits for this thread. FrameArrived runs on the free-threaded
            // pool and can still be inside CopyFromSurface after the worker has left the loop.
            // Disposing the session under that callback is a native crash seconds after the preview
            // has already closed.
            while (Volatile.Read(ref inFlight) != 0)
            {
                Thread.Sleep(1);
            }
        }
    }

    /// <summary>
    /// Low-rate desktop polling of a display target when Graphics Capture is unavailable. Slow on
    /// purpose: this is the degraded path, and the point is that the preview moves.
    ///
    /// Only display targets reach here. A window target must never be polled this way: BitBlt of the
    /// window's rectangle returns whatever window is on top of it, which is how the monitor ended up
    /// showing Athlon's own shell as if it were the operated application.
    /// </summary>
    private void RunDesktopPolling(ComputerUseMirrorTarget target, int generation, CancellationToken token)
    {
        if (target.TargetsWindow)
        {
            SetMode(ComputerUseMirrorMode.Unavailable);
            return;
        }

        SetMode(ComputerUseMirrorMode.DesktopPolling);
        Interlocked.Exchange(ref _sessionHasFrame, 0);

        while (!_stopRequested
            && !token.IsCancellationRequested
            && Volatile.Read(ref _generation) == generation)
        {
            try
            {
                PublishDesktopRect(target);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine($"[ComputerUseMirror] desktop poll failed: {ex.Message}");
            }

            Wait(token, FallbackInterval);
        }
    }

    /// <summary>BitBlts the target's desktop rectangle and publishes it as a downscaled Bgra32 frame.</summary>
    private void PublishDesktopRect(ComputerUseMirrorTarget target)
    {
        var (left, top, width, height) = ResolveDesktopRect(target);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return;
        }

        var memoryDc = CreateCompatibleDC(screenDc);
        if (memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (bitmap == IntPtr.Zero)
            {
                return;
            }

            previous = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, SourceCopy | CaptureBlt))
            {
                return;
            }

            var captured = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            var fitted = ComputerUseScreenshotSizing.FitWithin(width, height, MaxLongestEdge);
            BitmapSource scaled = fitted.Width == width && fitted.Height == height
                ? captured
                : new TransformedBitmap(
                    captured,
                    new ScaleTransform(fitted.Width / (double)width, fitted.Height / (double)height));

            // The mirror paints into one Bgra32 WriteableBitmap, so the GDI path must agree with the
            // Graphics Capture path on format rather than hand the UI whatever BitBlt produced.
            var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            var stride = fitted.Width * 4;
            var pixels = Feed.Rent(stride * fitted.Height);
            try
            {
                converted.CopyPixels(pixels, stride, 0);
            }
            catch
            {
                Feed.Recycle(pixels);
                throw;
            }

            if (!Feed.Publish(pixels, fitted.Width, fitted.Height, stride))
            {
                Feed.Recycle(pixels);
            }
            else
            {
                MarkFrame();
            }
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                SelectObject(memoryDc, previous);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                DeleteDC(memoryDc);
            }

            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Region to poll. Only reachable for display targets, so the monitor is resolved from the
    /// rectangle's centre; a window target never gets polled (see <see cref="RunDesktopPolling"/>).
    /// </summary>
    private static (int Left, int Top, int Width, int Height) ResolveDesktopRect(ComputerUseMirrorTarget target)
    {
        var centerX = target.Left + Math.Max(1, target.Width / 2);
        var centerY = target.Top + Math.Max(1, target.Height / 2);
        if (ComputerUseCaptureService.TryGetMonitorBoundsAt(centerX, centerY, out var monitor))
        {
            return (monitor.Left, monitor.Top, monitor.Width, monitor.Height);
        }

        return (target.Left, target.Top, target.Width, target.Height);
    }

    /// <summary>Copies one composited surface into the feed as raw Bgra32.</summary>
    private void PublishSurface(Wd3d.IDirect3DSurface surface, int width, int height)
    {
        using var software = Wimg.SoftwareBitmap
            .CreateCopyFromSurfaceAsync(surface)
            .AsTask()
            .GetAwaiter()
            .GetResult();

        var stride = width * 4;
        var pixels = Feed.Rent(stride * height);
        try
        {
            software.CopyToBuffer(pixels.AsBuffer());
        }
        catch
        {
            Feed.Recycle(pixels);
            throw;
        }

        if (!Feed.Publish(pixels, width, height, stride))
        {
            // The UI has not copied the previous frame yet. Recycle instead of queueing: a mirror
            // that shows old pictures is worse than one that skips a frame.
            Feed.Recycle(pixels);
            return;
        }

        MarkFrame();
    }

    private void MarkFrame()
    {
        // Only the first frame of a session is worth a notification: the feed already raises one per
        // frame for the paint, and announcing every frame again would double the dispatcher traffic
        // at 30 fps for a badge that only changes once.
        if (Interlocked.Exchange(ref _sessionHasFrame, 1) == 0)
        {
            NotifyChanged();
        }
    }

    private void SetMode(ComputerUseMirrorMode mode)
    {
        if (Interlocked.Exchange(ref _mode, (int)mode) == (int)mode)
        {
            return;
        }

        NotifyChanged();
    }

    /// <summary>
    /// Marks the target as not mirrorable and records why. Passing null clears the reason, so a
    /// target that starts working again does not keep the monitor's error text.
    /// </summary>
    private void SetUnavailable(string? reason)
    {
        var previous = Volatile.Read(ref _unavailableReason);
        if (string.Equals(previous, reason, StringComparison.Ordinal))
        {
            SetMode(ComputerUseMirrorMode.Unavailable);
            return;
        }

        Volatile.Write(ref _unavailableReason, reason);
        SetMode(ComputerUseMirrorMode.Unavailable);
        NotifyChanged();
    }

    private void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static void Wait(CancellationToken token, TimeSpan interval)
    {
        try
        {
            if (token.WaitHandle.WaitOne(interval))
            {
                throw new OperationCanceledException(token);
            }
        }
        catch (ObjectDisposedException)
        {
            // Stop released the token source while this thread was parked on it.
            throw new OperationCanceledException();
        }
    }

    private static Wgc.GraphicsCaptureItem CreateItem(ComputerUseMirrorTarget target)
    {
        // Only a real window target may be captured by handle; a display target resolves a monitor
        // instead. Guarding here keeps a zero handle from ever reaching CreateForWindow.
        if (!target.TargetsWindow && target.Kind != ComputerUseMirrorTargetKind.Monitor)
        {
            throw new InvalidOperationException("The mirror target cannot be captured.");
        }

        var initHr = RoInitialize(RoInitMultithreaded);
        if (initHr < 0 && initHr != RpcChangedMode)
        {
            Marshal.ThrowExceptionForHR(initHr);
        }

        nint className = 0;
        nint itemPointer = 0;
        IGraphicsCaptureItemInterop? factory = null;
        try
        {
            var typeName = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(
                WindowsCreateString(typeName, typeName.Length, out className));
            var interopIid = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, in interopIid, out factory));

            var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            if (target.TargetsWindow)
            {
                Marshal.ThrowExceptionForHR(
                    factory.CreateForWindow(new IntPtr(target.WindowHandle), in itemIid, out itemPointer));
            }
            else
            {
                var centerX = target.Left + Math.Max(1, target.Width / 2);
                var centerY = target.Top + Math.Max(1, target.Height / 2);
                var monitor = MonitorFromPoint(new NativePoint { X = centerX, Y = centerY }, MonitorDefaultToNearest);
                if (monitor == IntPtr.Zero)
                {
                    throw new InvalidOperationException("No monitor contains the mirrored rectangle.");
                }

                Marshal.ThrowExceptionForHR(factory.CreateForMonitor(monitor, in itemIid, out itemPointer));
            }

            return (Wgc.GraphicsCaptureItem)Marshal.GetObjectForIUnknown(itemPointer);
        }
        finally
        {
            if (itemPointer != 0)
            {
                Marshal.Release(itemPointer);
            }

            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }

            if (className != 0)
            {
                WindowsDeleteString(className);
            }

            // S_OK and S_FALSE require a matching call; RPC_E_CHANGED_MODE does not.
            if (initHr >= 0)
            {
                RoUninitialize();
            }
        }
    }

    private static Wd3d.IDirect3DDevice CreateCaptureDevice()
    {
        nint d3dDevice = 0;
        nint immediateContext = 0;
        nint dxgiDevice = 0;
        nint winrtDevice = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(
                0,
                D3dDriverTypeHardware,
                0,
                D3d11CreateDeviceBgraSupport,
                0,
                0,
                D3d11SdkVersion,
                out d3dDevice,
                out _,
                out immediateContext));
            var dxgiDeviceIid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3dDevice, in dxgiDeviceIid, out dxgiDevice));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out winrtDevice));
            return (Wd3d.IDirect3DDevice)Marshal.GetObjectForIUnknown(winrtDevice);
        }
        finally
        {
            if (winrtDevice != 0)
            {
                Marshal.Release(winrtDevice);
            }

            if (dxgiDevice != 0)
            {
                Marshal.Release(dxgiDevice);
            }

            if (immediateContext != 0)
            {
                Marshal.Release(immediateContext);
            }

            if (d3dDevice != 0)
            {
                Marshal.Release(d3dDevice);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _targets.Changed -= OnTargetChanged;
        Stop();
        GC.SuppressFinalize(this);
    }

    private const uint RoInitMultithreaded = 1;
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const uint D3dDriverTypeHardware = 1;
    private const uint D3d11CreateDeviceBgraSupport = 0x20;
    private const uint D3d11SdkVersion = 7;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SourceCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(nint window, in Guid iid, out nint result);

        [PreserveSig]
        int CreateForMonitor(nint monitor, in Guid iid, out nint result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(uint initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        int length,
        out nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(
        nint activatableClassId,
        in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IGraphicsCaptureItemInterop factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint pAdapter,
        uint driverType,
        nint software,
        uint flags,
        nint pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr deviceContext, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr handle);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr destination,
        int x,
        int y,
        int width,
        int height,
        IntPtr source,
        int sourceX,
        int sourceY,
        uint rasterOperation);
}
