using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Athlon.Agent.App.Services;

/// <summary>Captures the Athlon main window (including WebView2 pixels) for Capture Window.</summary>
public static class WindowCaptureService
{
    private const int SourceCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;
    private const int DwmExtendedFrameBounds = 9;

    public static WindowCaptureResult CaptureMainWindow()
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

        var source = CaptureScreenRect(left, top, width, height);
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(stream);
        return new WindowCaptureResult(
            Convert.ToBase64String(stream.ToArray()),
            source.PixelWidth,
            source.PixelHeight);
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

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

public readonly record struct WindowCaptureResult(string PngBase64, int Width, int Height);
