using System.Windows;
using System.Windows.Input;

namespace Athlon.Agent.App.Windows;

public sealed partial class RecordWindowToolbarWindow : Window
{
    public event EventHandler<string>? CommandRequested;

    private Point? _dragOffset;
    private readonly Window _owner;

    public RecordWindowToolbarWindow(Window owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        InitializeComponent();
        Owner = owner;
        Loaded += (_, _) => PositionDefault();
    }

    public bool PrivacyEnabled => PrivacyCheck.IsChecked == true;

    public void ApplyState(string phase, long elapsedMs, string? error, bool hasRecording)
    {
        var normalized = string.IsNullOrWhiteSpace(phase) ? "idle" : phase.Trim().ToLowerInvariant();
        var isLive = normalized == "recording";
        var isPaused = normalized == "paused";
        var isIdle = !isLive && !isPaused;

        StartButton.Visibility = isIdle ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;
        ResumeButton.Visibility = isPaused ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Visibility = isLive || isPaused ? Visibility.Visible : Visibility.Collapsed;
        RecordingDot.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;
        PrivacyCheck.IsEnabled = isIdle;
        SaveButton.IsEnabled = hasRecording || isLive || isPaused;
        ElapsedText.Text = FormatElapsed(elapsedMs);

        RootBorder.BorderBrush = isLive
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x8C, 0xEF, 0x44, 0x44))
            : isPaused
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x80, 0xF5, 0x9E, 0x0B))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

        if (string.IsNullOrWhiteSpace(error))
        {
            ErrorText.Visibility = Visibility.Collapsed;
            ErrorText.Text = string.Empty;
        }
        else
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Screen-space bounds of the floating chrome (for capture masking).</summary>
    public bool TryGetScreenBounds(out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        if (!IsVisible || !IsLoaded)
        {
            return false;
        }

        try
        {
            var topLeft = RootBorder.PointToScreen(new Point(0, 0));
            var bottomRight = RootBorder.PointToScreen(new Point(RootBorder.ActualWidth, RootBorder.ActualHeight));
            left = (int)Math.Floor(topLeft.X);
            top = (int)Math.Floor(topLeft.Y);
            width = Math.Max(1, (int)Math.Ceiling(bottomRight.X - topLeft.X));
            height = Math.Max(1, (int)Math.Ceiling(bottomRight.Y - topLeft.Y));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void PositionDefault()
    {
        var ownerLeft = _owner.Left;
        var ownerTop = _owner.Top;
        if (_owner.WindowState == WindowState.Maximized)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(_owner).Handle;
            if (handle != IntPtr.Zero
                && Services.WindowCaptureService.TryGetWindowScreenBounds(handle, out var l, out var t, out _, out _))
            {
                ownerLeft = l;
                ownerTop = t;
            }
        }

        Left = ownerLeft + 24;
        Top = ownerTop + 72;
        ClampToOwner();
    }

    private void Header_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _dragOffset = e.GetPosition(this);
        CaptureMouse();
        MouseMove += OnDragMouseMove;
        MouseLeftButtonUp += OnDragMouseLeftButtonUp;
        LostMouseCapture += OnDragLostCapture;
        e.Handled = true;
    }

    private void OnDragMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOffset is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var screen = PointToScreen(e.GetPosition(this));
        Left = screen.X - _dragOffset.Value.X;
        Top = screen.Y - _dragOffset.Value.Y;
        ClampToOwner();
    }

    private void OnDragMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndDrag();

    private void OnDragLostCapture(object sender, MouseEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (_dragOffset is null)
        {
            return;
        }

        _dragOffset = null;
        MouseMove -= OnDragMouseMove;
        MouseLeftButtonUp -= OnDragMouseLeftButtonUp;
        LostMouseCapture -= OnDragLostCapture;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void ClampToOwner()
    {
        if (!TryGetOwnerScreenBounds(out var left, out var top, out var width, out var height))
        {
            return;
        }

        var toolbarW = Math.Max(ActualWidth, RootBorder.ActualWidth);
        var toolbarH = Math.Max(ActualHeight, RootBorder.ActualHeight);
        if (toolbarW <= 0) toolbarW = 280;
        if (toolbarH <= 0) toolbarH = 120;

        // Keep a small handle on-screen within the Athlon main window — including the
        // native right workspace tools column (outside the chat WebView).
        var minX = left + 8;
        var minY = top + 8;
        var maxX = left + width - Math.Min(80, toolbarW);
        var maxY = top + height - Math.Min(48, toolbarH);
        Left = Math.Clamp(Left, minX, Math.Max(minX, maxX));
        Top = Math.Clamp(Top, minY, Math.Max(minY, maxY));
    }

    private bool TryGetOwnerScreenBounds(out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        var handle = new System.Windows.Interop.WindowInteropHelper(_owner).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return Services.WindowCaptureService.TryGetWindowScreenBounds(handle, out left, out top, out width, out height);
    }

    private void StartButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "start");

    private void PauseButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "pause");

    private void ResumeButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "resume");

    private void StopButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "stop");

    private void SaveButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "save");

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(this, "close");

    private static string FormatElapsed(long ms)
    {
        var total = Math.Max(0, ms / 1000);
        var m = total / 60;
        var s = total % 60;
        return $"{m}:{s:00}";
    }
}
