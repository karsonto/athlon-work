using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Athlon.Agent.App.Services;

/// <summary>Captures the Athlon main window (including WebView2 pixels) for Capture Window.</summary>
public static class WindowCaptureService
{
    private const int SourceCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;
    private const int DwmExtendedFrameBounds = 9;

    public readonly record struct ScreenRect(int Left, int Top, int Width, int Height);

    public static WindowCaptureResult CaptureMainWindow(ScreenRect? excludeScreenRect = null)
    {
        var window = Application.Current?.MainWindow
            ?? throw new InvalidOperationException("Main window is not available.");
        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("Main window handle is not available.");
        }

        if (!TryGetVisibleBounds(handle, out var left, out var top, out var width, out var height))
        {
            throw new InvalidOperationException("Unable to resolve the main window bounds.");
        }

        TryGetClientContentBounds(
            handle,
            left,
            top,
            out var contentLeft,
            out var contentTop,
            out var contentWidth,
            out var contentHeight);

        var source = CaptureScreenRect(left, top, width, height);
        if (excludeScreenRect is { } exclude)
        {
            source = MaskScreenRect(source, left, top, exclude);
        }

        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(stream);
        return new WindowCaptureResult(
            Convert.ToBase64String(stream.ToArray()),
            source.PixelWidth,
            source.PixelHeight,
            contentLeft,
            contentTop,
            contentWidth,
            contentHeight);
    }

    /// <summary>Public wrapper for DWM/window screen bounds (used by floating chrome clamping).</summary>
    public static bool TryGetWindowScreenBounds(
        IntPtr handle,
        out int left,
        out int top,
        out int width,
        out int height) =>
        TryGetVisibleBounds(handle, out left, out top, out width, out height);

    private static BitmapSource MaskScreenRect(
        BitmapSource source,
        int captureLeft,
        int captureTop,
        ScreenRect exclude)
    {
        if (exclude.Width <= 0 || exclude.Height <= 0)
        {
            return source;
        }

        var x = exclude.Left - captureLeft;
        var y = exclude.Top - captureTop;
        var w = exclude.Width;
        var h = exclude.Height;
        // Expand slightly for shadow / DPI rounding.
        x -= 4;
        y -= 4;
        w += 8;
        h += 8;

        if (x >= source.PixelWidth || y >= source.PixelHeight || x + w <= 0 || y + h <= 0)
        {
            return source;
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
            dc.DrawRectangle(
                new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x15)),
                null,
                new Rect(x, y, w, h));
        }

        var bitmap = new RenderTargetBitmap(
            source.PixelWidth,
            source.PixelHeight,
            source.DpiX <= 0 ? 96 : source.DpiX,
            source.DpiY <= 0 ? 96 : source.DpiY,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    public static void CopyPngToClipboard(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        using var stream = new MemoryStream(pngBytes);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        Clipboard.SetImage(decoder.Frames[0]);
    }

    public static bool TrySavePngWithDialog(byte[] pngBytes, string? suggestedFileName, out string? savedPath)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        savedPath = null;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save Capture",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png",
            FileName = string.IsNullOrWhiteSpace(suggestedFileName)
                ? $"athlon-capture-{DateTime.Now:yyyyMMdd-HHmmss}.png"
                : suggestedFileName
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return false;
        }

        File.WriteAllBytes(dialog.FileName, pngBytes);
        savedPath = dialog.FileName;
        return true;
    }

    public static bool TrySaveVideoWithDialog(
        byte[] videoBytes,
        string? suggestedFileName,
        string? mimeType,
        out string? savedPath)
    {
        ArgumentNullException.ThrowIfNull(videoBytes);
        savedPath = null;
        var isMp4 = mimeType?.Contains("mp4", StringComparison.OrdinalIgnoreCase) == true;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save Recording",
            Filter = isMp4
                ? "MP4 video (*.mp4)|*.mp4|WebM video (*.webm)|*.webm"
                : "WebM video (*.webm)|*.webm|MP4 video (*.mp4)|*.mp4",
            DefaultExt = isMp4 ? ".mp4" : ".webm",
            FileName = string.IsNullOrWhiteSpace(suggestedFileName)
                ? $"athlon-record-{DateTime.Now:yyyyMMdd-HHmmss}.{(isMp4 ? "mp4" : "webm")}"
                : suggestedFileName
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return false;
        }

        File.WriteAllBytes(dialog.FileName, videoBytes);
        savedPath = dialog.FileName;
        return true;
    }

    private static bool TryGetVisibleBounds(IntPtr handle, out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        if (!GetWindowRect(handle, out var native))
        {
            return false;
        }

        var bounds = native;
        if (DwmGetWindowAttribute(handle, DwmExtendedFrameBounds, out var extended, Marshal.SizeOf<NativeRect>()) == 0
            && extended.Right > extended.Left
            && extended.Bottom > extended.Top)
        {
            bounds = extended;
        }

        width = bounds.Right - bounds.Left;
        height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        left = bounds.Left;
        top = bounds.Top;
        return true;
    }

    /// <summary>
    /// Maps the window client area into capture-bitmap coordinates so the WebView can
    /// mask floating chrome (e.g. the record toolbar) without hiding it every frame.
    /// </summary>
    private static void TryGetClientContentBounds(
        IntPtr handle,
        int captureLeft,
        int captureTop,
        out int contentLeft,
        out int contentTop,
        out int contentWidth,
        out int contentHeight)
    {
        contentLeft = 0;
        contentTop = 0;
        contentWidth = 0;
        contentHeight = 0;

        if (!GetClientRect(handle, out var client))
        {
            return;
        }

        contentWidth = client.Right - client.Left;
        contentHeight = client.Bottom - client.Top;
        if (contentWidth <= 0 || contentHeight <= 0)
        {
            return;
        }

        var topLeft = new NativePoint { X = client.Left, Y = client.Top };
        if (!ClientToScreen(handle, ref topLeft))
        {
            contentWidth = 0;
            contentHeight = 0;
            return;
        }

        contentLeft = topLeft.X - captureLeft;
        contentTop = topLeft.Y - captureTop;
    }

    private static BitmapSource CaptureScreenRect(int left, int top, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to acquire the desktop device context.");
        }

        var memoryDc = CreateCompatibleDC(screenDc);
        if (memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            throw new InvalidOperationException("Unable to allocate the capture device context.");
        }

        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("Unable to allocate the capture bitmap.");
            }

            previous = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, SourceCopy | CaptureBlt))
            {
                throw new InvalidOperationException("Window capture failed.");
            }

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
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

            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        out NativeRect rect,
        int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        int rop);
}

public readonly record struct WindowCaptureResult(
    string PngBase64,
    int Width,
    int Height,
    int ContentLeft,
    int ContentTop,
    int ContentWidth,
    int ContentHeight);
