using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services.ComputerUse;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.App.Windows;

/// <summary>
/// Floating monitor for Computer Use: the latest frame the agent captured from, the last few desktop
/// actions it took, a pause that hands the desktop back to the user, and a stop button.
///
/// It deliberately has no input box. Instructions belong in the chat composer, which the agent
/// already reads; a second composer split the user's attention and had to be kept in sync with the
/// one that actually drives the run. What was missing was the opposite of input — visibility, and a
/// way to take the desktop back without ending the run.
///
/// The picture doubles as the zoom surface: a control the agent clicks in a corner of a downscaled
/// preview is unreadable, so the frame can be zoomed and panned in place without tearing down the
/// monitor or pausing the live feed.
///
/// While the window is visible it paints a continuous mirror of the window the agent is looking at
/// (<see cref="ComputerUseMirror"/>), falling back to the last snapshot the agent reasoned from when
/// no live frame is available. Being visible is what gates the mirror: a closed preview must not
/// leave a capture session running over someone's desktop.
/// </summary>
public partial class ComputerUseMonitorWindow : Window
{
    private const int MaxActionLines = 4;

    private const double MinZoom = 1.0;
    private const double MaxZoom = 6.0;
    private const double ZoomStep = 1.25;

    private readonly MainShellViewModel _shell;
    private readonly ComputerUseMonitorFeed _feed;
    private readonly ComputerUseMirror _mirror;
    private readonly ComputerUsePointerGate _pointerGate;
    private readonly DispatcherTimer _refresh;

    /// <summary>Reused paint target: reallocating per frame would churn the LOH at 30 fps.</summary>
    private WriteableBitmap? _liveBitmap;
    private long _consumedLiveVersion;
    private IReadOnlyList<string> _lastActions = Array.Empty<string>();

    private double _zoom = MinZoom;
    private Point _panOffset;
    private Point? _dragOrigin;
    private Point _dragStartOffset;
    private bool _dragged;
    private int _livePaintPosted;
    private bool _tearingDown;

    private const int GwlexStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    public ComputerUseMonitorWindow(
        MainShellViewModel shell,
        ComputerUseMonitorFeed feed,
        ComputerUseMirror mirror,
        ComputerUsePointerGate pointerGate)
    {
        _shell = shell;
        _feed = feed;
        _mirror = mirror;
        _pointerGate = pointerGate;
        InitializeComponent();
        DataContext = shell;

        _feed.Updated += OnFrameUpdated;
        _mirror.Feed.Updated += OnLiveFrameUpdated;
        _mirror.Changed += OnMirrorChanged;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _refresh.Tick += OnRefreshTick;
        _refresh.Start();
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        IsVisibleChanged += OnIsVisibleChanged;
        Closing += OnClosing;
        Closed += OnClosed;
        KeyDown += OnKeyDown;
    }

    /// <summary>
    /// The preview is a tool window over the chat shell. Clicks must reach Pause / Stop / close,
    /// and the keyboard must stay in the composer the whole time the preview is open or closing.
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(handle, GwlexStyle);
        SetWindowLong(handle, GwlexStyle, style | new IntPtr(WsExToolWindow | WsExNoActivate));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The mirror is topmost and repaints continuously, so it has to be invisible to capture or
        // every desktop frame the agent takes would contain this window — including its own picture.
        ComputerUseCaptureExclusion.Exclude(this);
        Refresh();
        SyncMirror();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Queued Background paints can still run after Close returns. Drop them before the HWND
        // goes away so a late frame cannot touch a destroyed preview.
        _tearingDown = true;
        _refresh.Stop();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => SyncMirror();

    /// <summary>Runs the capture thread only while the preview is actually on screen.</summary>
    private void SyncMirror()
    {
        if (IsVisible)
        {
            _mirror.Start();
        }
        else
        {
            _mirror.Stop();
            _liveBitmap = null;
            _consumedLiveVersion = 0;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _refresh.Stop();
        _refresh.Tick -= OnRefreshTick;
        _feed.Updated -= OnFrameUpdated;
        _mirror.Feed.Updated -= OnLiveFrameUpdated;
        _mirror.Changed -= OnMirrorChanged;
        _mirror.Stop();

        // Closing the monitor must not leave the agent parked at a gate the user can no longer see
        // or release. Resume before going away, or a paused run would hang until it was stopped.
        _pointerGate.SetSuspended(false);

        // Disarm after this Closed handler returns. Toggling here would re-enter Close() on a
        // window that is already shutting down and can crash the shell; it also left keyboard
        // focus on the destroyed preview so the chat composer could not type.
        if (_shell.IsComputerUseActive)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_shell.IsComputerUseActive
                    && _shell.ToggleComputerUseCommand.CanExecute(null))
                {
                    _shell.ToggleComputerUseCommand.Execute(null);
                }
            });
        }
    }

    private void OnFrameUpdated(object? sender, EventArgs e)
    {
        if (_tearingDown || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
    }

    private void OnRefreshTick(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (_tearingDown || !IsLoaded)
        {
            return;
        }

        // The snapshot is the picture the model reasoned from, and it is only ever right when the
        // mirror is not painting: overwriting a live frame with it would drop the preview back to a
        // still image every 600 ms, which is exactly the lag this window exists to remove.
        if (!_mirror.IsProducingFrames
            && _feed.Current is { } snapshot
            && !ReferenceEquals(Thumbnail.Source, snapshot))
        {
            Thumbnail.Source = snapshot;
            _liveBitmap = null;
            _consumedLiveVersion = 0;
        }

        var suspended = _pointerGate.IsSuspended;
        StopButton.IsEnabled = _shell.IsBusy;
        PauseButton.IsEnabled = _shell.IsBusy || suspended;
        PauseButton.Content = suspended
            ? Strings.Get("ComputerUse_MonitorResume")
            : Strings.Get("ComputerUse_MonitorPause");

        // The status line is the only place that can explain a frozen picture. A paused run and an
        // uncapturable window are both "not moving", but only one of them is the user's own doing,
        // so the explanation wins over both while it is true.
        if (_mirror.Mode == ComputerUseMirrorMode.Unavailable)
        {
            StatusText.Text = DescribeUnavailable();
        }
        else
        {
            StatusText.Text = suspended
                ? Strings.Get("ComputerUse_MonitorPaused")
                : _shell.IsBusy
                    ? Strings.Get("ComputerUse_MonitorBusy")
                    : Strings.Get("ComputerUse_MonitorIdle");
        }

        // Rebuilding the list every 600 ms handed the ItemsControl a new collection that was
        // identical to the old one, so it re-templated the action lines on every tick.
        var actions = RecentActions();
        if (!actions.SequenceEqual(_lastActions, StringComparer.Ordinal))
        {
            _lastActions = actions;
            Actions.ItemsSource = actions;
        }

        UpdateLiveBadge();
    }

    private IReadOnlyList<string> RecentActions()
    {
        var lines = new List<string>(MaxActionLines);
        for (var index = _shell.Messages.Count - 1; index >= 0 && lines.Count < MaxActionLines; index--)
        {
            var line = _shell.Messages[index].ComputerUseActionLine;
            if (!string.IsNullOrEmpty(line))
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    // ---- Live mirror ------------------------------------------------------

    private void OnLiveFrameUpdated(object? sender, EventArgs e) => PostLiveFrame();

    private void OnMirrorChanged(object? sender, EventArgs e) => PostLiveFrame();

    private void PostLiveFrame()
    {
        if (_tearingDown || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        // One pending paint is enough: the feed already keeps only the newest frame. Background
        // sits below Input, so a live mirror cannot starve the close button or the rest of the shell.
        if (Interlocked.Exchange(ref _livePaintPosted, 1) == 1)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, PaintLiveFrame);
    }

    private void PaintLiveFrame()
    {
        Interlocked.Exchange(ref _livePaintPosted, 0);
        var consumed = _consumedLiveVersion;
        if (!_mirror.Feed.TryConsume(ref consumed, out var frame))
        {
            if (!_tearingDown && IsLoaded)
            {
                UpdateLiveBadge();
            }

            return;
        }

        _consumedLiveVersion = consumed;
        try
        {
            if (_tearingDown || !IsLoaded)
            {
                return;
            }

            if (_liveBitmap is null
                || _liveBitmap.PixelWidth != frame.Width
                || _liveBitmap.PixelHeight != frame.Height)
            {
                _liveBitmap = new WriteableBitmap(
                    frame.Width,
                    frame.Height,
                    96,
                    96,
                    ComputerUseMirrorFeed.MirrorFrame.Format,
                    null);
                Thumbnail.Source = _liveBitmap;
            }

            _liveBitmap.WritePixels(
                new Int32Rect(0, 0, frame.Width, frame.Height),
                frame.Pixels,
                frame.Stride,
                0);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A paint that lands after the preview has closed must not take the shell down with it.
            System.Diagnostics.Debug.WriteLine($"[ComputerUseMonitor] paint skipped: {exception.Message}");
        }
        finally
        {
            // Hand the buffer back or the capture thread allocates a fresh multi-megabyte array into
            // the large object heap for every single frame.
            _mirror.Feed.Recycle(frame.Pixels);
        }

        if (_tearingDown || !IsLoaded)
        {
            return;
        }

        UpdateLiveBadge();
        if (_mirror.Feed.Version > _consumedLiveVersion)
        {
            PostLiveFrame();
        }
    }

    private void UpdateLiveBadge()
    {
        var mode = _mirror.Mode;
        var live = _mirror.IsProducingFrames && mode != ComputerUseMirrorMode.Unavailable;

        // Three states, not two. "Unavailable" has to be visible: the picture on screen is a frozen
        // last-known-good frame, and a badge that silently disappeared would read as "the mirror is
        // just not running" rather than "this window cannot be mirrored".
        LiveBadge.Visibility = live || mode == ComputerUseMirrorMode.Unavailable
            ? Visibility.Visible
            : Visibility.Collapsed;

        LiveBadge.ToolTip = mode switch
        {
            ComputerUseMirrorMode.Window => Strings.Get("ComputerUse_MonitorLiveWindow"),
            ComputerUseMirrorMode.Monitor => Strings.Get("ComputerUse_MonitorLiveMonitor"),
            // Worth surfacing: this is the degraded path, and a user who expects 30 fps should be
            // told why they are seeing four instead of being left to guess.
            ComputerUseMirrorMode.DesktopPolling => Strings.Get("ComputerUse_MonitorLivePolling"),
            ComputerUseMirrorMode.Unavailable => DescribeUnavailable(),
            _ => Strings.Get("ComputerUse_MonitorLive")
        };
    }

    /// <summary>
    /// Why the live mirror gave up on the current target, in the capture backend's own words.
    ///
    /// The picture stays on the last frame that was actually correct, so the only way the user can
    /// tell "nothing has changed" from "this window cannot be captured" is this text. Chromium/CEF
    /// clients such as the OA suite are the common cause: they host their UI in a DirectComposition
    /// surface that neither Graphics Capture nor PrintWindow renders on every machine.
    /// </summary>
    private string DescribeUnavailable()
    {
        var reason = _mirror.UnavailableReason;
        return string.IsNullOrWhiteSpace(reason)
            ? Strings.Get("ComputerUse_MonitorUnavailable")
            : Strings.Format("ComputerUse_MonitorUnavailableReason", reason);
    }

    private void Header_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        // Disarm first so the shell closes this preview from a live window, then puts the caret
        // back in the chat composer. Closing here and toggling from Closed re-entered Close().
        if (_shell.IsComputerUseActive
            && _shell.ToggleComputerUseCommand.CanExecute(null))
        {
            _shell.ToggleComputerUseCommand.Execute(null);
            return;
        }

        Close();
    }

    private void StopButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_shell.StopCommand.CanExecute(null))
        {
            _shell.StopCommand.Execute(null);
        }
    }

    /// <summary>
    /// Hands the desktop to the user, or gives it back.
    ///
    /// Pausing does not cancel the run: the next action parks inside
    /// <see cref="ComputerUsePointerGate.WaitWhileSuspendedAsync"/> until Resume, so the plan
    /// survives the handover instead of being re-derived after a refusal.
    /// </summary>
    private void PauseButton_OnClick(object sender, RoutedEventArgs e)
    {
        _pointerGate.SetSuspended(!_pointerGate.IsSuspended);
        Refresh();
    }

    // ---- Zoom surface -----------------------------------------------------

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _zoom > MinZoom)
        {
            ResetZoom();
            e.Handled = true;
        }
    }

    private void Preview_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Thumbnail.Source is null)
        {
            return;
        }

        _dragOrigin = e.GetPosition(PreviewHost);
        _dragStartOffset = _panOffset;
        _dragged = false;
        PreviewHost.CaptureMouse();
    }

    private void Preview_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var current = e.GetPosition(PreviewHost);
        var dx = current.X - origin.X;
        var dy = current.Y - origin.Y;

        // Mouse jitter is not a pan. Only a deliberate drag both moves the picture and cancels the
        // click that would otherwise toggle zoom.
        if (!_dragged
            && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragged = true;
        if (_zoom <= MinZoom)
        {
            return;
        }

        ApplyOffset(new Point(_dragStartOffset.X + dx, _dragStartOffset.Y + dy));
    }

    private void Preview_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragOrigin is null)
        {
            return;
        }

        _dragOrigin = null;
        PreviewHost.ReleaseMouseCapture();

        // A click (no drag) toggles between the fitted view and a readable zoom level.
        if (_dragged)
        {
            return;
        }

        if (_zoom > MinZoom)
        {
            ResetZoom();
        }
        else
        {
            ApplyZoom(ZoomStep * 2);
        }
    }

    private void Preview_OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Thumbnail.Source is null)
        {
            return;
        }

        ApplyZoom(e.Delta > 0 ? _zoom * ZoomStep : _zoom / ZoomStep);
        e.Handled = true;
    }

    private void ApplyZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        PreviewScale.ScaleX = _zoom;
        PreviewScale.ScaleY = _zoom;

        if (_zoom <= MinZoom)
        {
            _panOffset = default;
            PreviewOffset.X = 0;
            PreviewOffset.Y = 0;
            return;
        }

        // Re-clamp: zooming out can leave the previous offset pointing at empty space.
        ApplyOffset(_panOffset);
    }

    /// <summary>
    /// Keeps the picture over its own frame. Without clamping, a drag can push the scaled image off
    /// the card and leave the user staring at the background with no way back except Esc.
    /// </summary>
    private void ApplyOffset(Point offset)
    {
        var bounds = PreviewHost.RenderSize;
        var maxX = Math.Max(0, bounds.Width * (_zoom - 1) / 2);
        var maxY = Math.Max(0, bounds.Height * (_zoom - 1) / 2);

        _panOffset = new Point(
            Math.Clamp(offset.X, -maxX, maxX),
            Math.Clamp(offset.Y, -maxY, maxY));
        PreviewOffset.X = _panOffset.X;
        PreviewOffset.Y = _panOffset.Y;
    }

    private void ResetZoom()
    {
        _zoom = MinZoom;
        _panOffset = default;
        PreviewScale.ScaleX = 1;
        PreviewScale.ScaleY = 1;
        PreviewOffset.X = 0;
        PreviewOffset.Y = 0;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern IntPtr GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern IntPtr SetWindowLong32(IntPtr window, int index, IntPtr value);

    private static IntPtr GetWindowLong(IntPtr window, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(window, index) : GetWindowLong32(window, index);

    private static void SetWindowLong(IntPtr window, int index, IntPtr value) =>
        _ = IntPtr.Size == 8
            ? SetWindowLongPtr64(window, index, value)
            : SetWindowLong32(window, index, value);
}
