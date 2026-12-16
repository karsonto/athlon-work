using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Athlon.Agent.App.Behaviors;

/// <summary>
/// Keeps windows inside the monitor work area (above the taskbar / beside docked bars)
/// so bottom chrome such as the sidebar account bar stays visible on small screens.
/// </summary>
internal static class WindowWorkArea
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const double EdgeMarginDip = 8;

    private static readonly DependencyProperty HookAttachedProperty =
        DependencyProperty.RegisterAttached(
            "HookAttached",
            typeof(bool),
            typeof(WindowWorkArea),
            new PropertyMetadata(false));

    private static readonly DependencyProperty FitAttachedProperty =
        DependencyProperty.RegisterAttached(
            "FitAttached",
            typeof(bool),
            typeof(WindowWorkArea),
            new PropertyMetadata(false));

    /// <summary>
    /// Installs maximize work-area clamping and fits the restored window into the
    /// current monitor work area (size, min size, and position).
    /// </summary>
    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        AttachMaximizeHook(window);
        AttachFitToWorkArea(window);
    }

    private static void AttachMaximizeHook(Window window)
    {
        if ((bool)window.GetValue(HookAttachedProperty))
        {
            return;
        }

        window.SetValue(HookAttachedProperty, true);

        if (window.IsLoaded || PresentationSource.FromVisual(window) is not null)
        {
            HookMaximize(window);
            return;
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            HookMaximize(window);
        }

        window.SourceInitialized += OnSourceInitialized;
    }

    private static void AttachFitToWorkArea(Window window)
    {
        if ((bool)window.GetValue(FitAttachedProperty))
        {
            return;
        }

        window.SetValue(FitAttachedProperty, true);

        // Clamp mins/size as soon as the HWND exists (before first paint when possible).
        if (window.IsLoaded || PresentationSource.FromVisual(window) is not null)
        {
            FitToWorkArea(window);
        }
        else
        {
            void OnSourceInitialized(object? sender, EventArgs e)
            {
                window.SourceInitialized -= OnSourceInitialized;
                FitToWorkArea(window);
            }

            window.SourceInitialized += OnSourceInitialized;
        }

        // Run again on Loaded so startup Maximized / Manual placement lands on the
        // real work area after the HWND is fully ready (avoids taskbar overlap).
        if (window.IsLoaded)
        {
            FitToWorkArea(window);
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            window.Loaded -= OnLoaded;
            FitToWorkArea(window);
        }

        window.Loaded += OnLoaded;
    }

    /// <summary>
    /// Clamps <see cref="Window.MinHeight"/> / <see cref="Window.MinWidth"/>, size, and
    /// position so the window stays inside the monitor work area.
    /// Maximized windows only get min-size clamping — never toggle
    /// <see cref="Window.WindowState"/>. Flipping Maximized↔Normal during startup
    /// breaks WebView2 HWND layout (blank sidebar + chat).
    /// </summary>
    public static void FitToWorkArea(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!TryGetWorkAreaDip(window, out var work))
        {
            work = SystemParameters.WorkArea;
        }

        if (work.Width <= 0 || work.Height <= 0)
        {
            return;
        }

        var availWidth = Math.Max(0, work.Width - (EdgeMarginDip * 2));
        var availHeight = Math.Max(0, work.Height - (EdgeMarginDip * 2));
        if (availWidth <= 0 || availHeight <= 0)
        {
            return;
        }

        // Always keep mins inside the work area (small / high-DPI screens).
        if (window.MinWidth > availWidth)
        {
            window.MinWidth = availWidth;
        }

        if (window.MinHeight > availHeight)
        {
            window.MinHeight = availHeight;
        }

        // Startup Maximized is handled by WM_GETMINMAXINFO. Do not thrash state here.
        if (window.WindowState == WindowState.Maximized)
        {
            return;
        }

        var width = double.IsNaN(window.Width) || window.Width <= 0 ? 0 : window.Width;
        var height = double.IsNaN(window.Height) || window.Height <= 0 ? 0 : window.Height;
        var layout = ComputeFit(
            work,
            EdgeMarginDip,
            window.MinWidth,
            window.MinHeight,
            width,
            height,
            window.Left,
            window.Top);

        window.MinWidth = layout.MinWidth;
        window.MinHeight = layout.MinHeight;
        window.Width = layout.Width;
        window.Height = layout.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = layout.Left;
        window.Top = layout.Top;
    }

    /// <summary>
    /// Pure layout helper for tests: clamp mins/size/position into <paramref name="work"/>.
    /// </summary>
    internal static FitResult ComputeFit(
        Rect work,
        double margin,
        double minWidth,
        double minHeight,
        double width,
        double height,
        double left,
        double top)
    {
        var availWidth = Math.Max(0, work.Width - (margin * 2));
        var availHeight = Math.Max(0, work.Height - (margin * 2));
        if (availWidth <= 0 || availHeight <= 0)
        {
            return new FitResult(minWidth, minHeight, width, height, left, top);
        }

        // Preferred mins from XAML must not exceed the usable work area (common on
        // 1080p @ 150% where work-area height is below MinHeight=720).
        var clampedMinWidth = Math.Min(minWidth, availWidth);
        var clampedMinHeight = Math.Min(minHeight, availHeight);

        var nextWidth = width <= 0 ? clampedMinWidth : width;
        var nextHeight = height <= 0 ? clampedMinHeight : height;
        nextWidth = Math.Clamp(nextWidth, clampedMinWidth, availWidth);
        nextHeight = Math.Clamp(nextHeight, clampedMinHeight, availHeight);

        var nextLeft = double.IsNaN(left)
            ? work.Left + ((work.Width - nextWidth) / 2)
            : left;
        var nextTop = double.IsNaN(top)
            ? work.Top + ((work.Height - nextHeight) / 2)
            : top;

        nextLeft = Math.Min(nextLeft, work.Right - nextWidth - margin);
        nextTop = Math.Min(nextTop, work.Bottom - nextHeight - margin);
        nextLeft = Math.Max(nextLeft, work.Left + margin);
        nextTop = Math.Max(nextTop, work.Top + margin);

        return new FitResult(
            clampedMinWidth,
            clampedMinHeight,
            nextWidth,
            nextHeight,
            nextLeft,
            nextTop);
    }

    internal readonly record struct FitResult(
        double MinWidth,
        double MinHeight,
        double Width,
        double Height,
        double Left,
        double Top);

    private static void HookMaximize(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                var work = monitorInfo.RcWork;
                var monitorRect = monitorInfo.RcMonitor;
                mmi.PtMaxPosition.X = Math.Abs(work.Left - monitorRect.Left);
                mmi.PtMaxPosition.Y = Math.Abs(work.Top - monitorRect.Top);
                mmi.PtMaxSize.X = Math.Abs(work.Right - work.Left);
                mmi.PtMaxSize.Y = Math.Abs(work.Bottom - work.Top);

                // When XAML MinHeight/MinWidth exceed the work area, Windows would
                // otherwise keep a min-track larger than max size and content can
                // spill under the taskbar even when "maximized".
                if (mmi.PtMinTrackSize.X > mmi.PtMaxSize.X)
                {
                    mmi.PtMinTrackSize.X = mmi.PtMaxSize.X;
                }

                if (mmi.PtMinTrackSize.Y > mmi.PtMaxSize.Y)
                {
                    mmi.PtMinTrackSize.Y = mmi.PtMaxSize.Y;
                }
            }
        }

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
        handled = true;
        return IntPtr.Zero;
    }

    private static bool TryGetWorkAreaDip(Window window, out Rect workAreaDip)
    {
        workAreaDip = default;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var monitorInfo = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return false;
        }

        var source = PresentationSource.FromVisual(window) as HwndSource
            ?? HwndSource.FromHwnd(hwnd);
        var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var work = monitorInfo.RcWork;
        var topLeft = fromDevice.Transform(new System.Windows.Point(work.Left, work.Top));
        var bottomRight = fromDevice.Transform(new System.Windows.Point(work.Right, work.Bottom));
        workAreaDip = new Rect(topLeft, bottomRight);
        return workAreaDip.Width > 0 && workAreaDip.Height > 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point PtReserved;
        public Point PtMaxSize;
        public Point PtMaxPosition;
        public Point PtMinTrackSize;
        public Point PtMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int CbSize;
        public RectNative RcMonitor;
        public RectNative RcWork;
        public uint DwFlags;
    }
}
