using System.Windows;
using System.Windows.Input;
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
/// </summary>
public partial class ComputerUseMonitorWindow : Window
{
    private const int MaxActionLines = 4;

    private const double MinZoom = 1.0;
    private const double MaxZoom = 6.0;
    private const double ZoomStep = 1.25;

    private readonly MainShellViewModel _shell;
    private readonly ComputerUseMonitorFeed _feed;
    private readonly ComputerUsePointerGate _pointerGate;
    private readonly DispatcherTimer _refresh;

    private double _zoom = MinZoom;
    private Point _panOffset;
    private Point? _dragOrigin;
    private Point _dragStartOffset;
    private bool _dragged;

    public ComputerUseMonitorWindow(
        MainShellViewModel shell,
        ComputerUseMonitorFeed feed,
        ComputerUsePointerGate pointerGate)
    {
        _shell = shell;
        _feed = feed;
        _pointerGate = pointerGate;
        InitializeComponent();
        DataContext = shell;

        _feed.Updated += OnFrameUpdated;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _refresh.Tick += OnRefreshTick;
        _refresh.Start();
        Loaded += (_, _) => Refresh();
        Closed += OnClosed;
        KeyDown += OnKeyDown;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _refresh.Stop();
        _refresh.Tick -= OnRefreshTick;
        _feed.Updated -= OnFrameUpdated;

        // Closing the monitor must not leave the agent parked at a gate the user can no longer see
        // or release. Resume before going away, or a paused run would hang until it was stopped.
        _pointerGate.SetSuspended(false);
    }

    private void OnFrameUpdated(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(Refresh);
        }
    }

    private void OnRefreshTick(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (Thumbnail.Source is null || !ReferenceEquals(Thumbnail.Source, _feed.Current))
        {
            Thumbnail.Source = _feed.Current;
        }

        var suspended = _pointerGate.IsSuspended;
        StopButton.IsEnabled = _shell.IsBusy;
        PauseButton.IsEnabled = _shell.IsBusy || suspended;
        PauseButton.Content = suspended
            ? Strings.Get("ComputerUse_MonitorResume")
            : Strings.Get("ComputerUse_MonitorPause");

        StatusText.Text = suspended
            ? Strings.Get("ComputerUse_MonitorPaused")
            : _shell.IsBusy
                ? Strings.Get("ComputerUse_MonitorBusy")
                : Strings.Get("ComputerUse_MonitorIdle");
        Actions.ItemsSource = RecentActions();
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

    private void Header_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();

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
}
