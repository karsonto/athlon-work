using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Athlon.Agent.App.Windows;

/// <summary>
/// A transparent, click-through overlay that flashes where Computer Use is about to act.
///
/// It is deliberately not the chat overlay: this window spans the whole virtual desktop, never takes
/// focus and never hit-tests, so a pulse drawn on top of another application cannot steal a click
/// from it. Everything is expressed in physical desktop pixels and converted to WPF units on the way
/// in, because the host reasons about the desktop in physical coordinates.
/// </summary>
public sealed class CuaActivityIndicatorWindow : Window
{
    private const double PulseMilliseconds = 420;
    private const double OutlineMilliseconds = 900;
    private const int GwlexStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private readonly Canvas _canvas = new();

    public CuaActivityIndicatorWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _canvas;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        SourceInitialized += OnSourceInitialized;
    }

    /// <summary>Makes the window invisible to the pointer and prevents it from activating.</summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(handle, GwlexStyle);
        SetWindowLong(
            handle,
            GwlexStyle,
            style | new IntPtr(WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate));
    }

    /// <summary>Pulses a ring at a physical desktop point.</summary>
    public void PulsePoint(int physicalX, int physicalY)
    {
        var (x, y) = ToDeviceIndependent(physicalX, physicalY);
        const double diameter = 34;

        var ring = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Stroke = new SolidColorBrush(Color.FromArgb(235, 46, 204, 113)),
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(60, 46, 204, 113)),
            Opacity = 0,
            RenderTransform = new ScaleTransform(0.5, 0.5),
            RenderTransformOrigin = new Point(0.5, 0.5)
        };

        Canvas.SetLeft(ring, x - (diameter / 2));
        Canvas.SetTop(ring, y - (diameter / 2));
        _canvas.Children.Add(ring);

        var transform = (ScaleTransform)ring.RenderTransform;
        var grow = new DoubleAnimation(0.5, 1.6, TimeSpan.FromMilliseconds(PulseMilliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(PulseMilliseconds));

        fade.Completed += (_, _) => _canvas.Children.Remove(ring);
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        ring.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Outlines a physical desktop rectangle, used for element and window targets.</summary>
    public void OutlineRect(int physicalX, int physicalY, int physicalWidth, int physicalHeight)
    {
        if (physicalWidth <= 0 || physicalHeight <= 0)
        {
            return;
        }

        var (x, y) = ToDeviceIndependent(physicalX, physicalY);
        var (right, bottom) = ToDeviceIndependent(physicalX + physicalWidth, physicalY + physicalHeight);

        var outline = new Rectangle
        {
            Width = Math.Max(1, right - x),
            Height = Math.Max(1, bottom - y),
            Stroke = new SolidColorBrush(Color.FromArgb(230, 46, 204, 113)),
            StrokeThickness = 2,
            StrokeDashArray = [4, 3],
            Fill = new SolidColorBrush(Color.FromArgb(26, 46, 204, 113))
        };

        Canvas.SetLeft(outline, x);
        Canvas.SetTop(outline, y);
        _canvas.Children.Add(outline);

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(OutlineMilliseconds))
        {
            BeginTime = TimeSpan.FromMilliseconds(260)
        };
        fade.Completed += (_, _) => _canvas.Children.Remove(outline);
        outline.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// Physical desktop pixels to WPF units. The window is positioned with
    /// <see cref="SystemParameters"/> (already device independent), so the conversion has to undo the
    /// virtual-screen origin first and then divide by the DPI scale.
    /// </summary>
    private (double X, double Y) ToDeviceIndependent(int physicalX, int physicalY)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;

        var virtualLeft = GetSystemMetrics(SmXVirtualScreen);
        var virtualTop = GetSystemMetrics(SmYVirtualScreen);

        return (
            (physicalX - virtualLeft) / scaleX,
            (physicalY - virtualTop) / scaleY);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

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
