using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media.Imaging;
using global::Windows.Graphics.Capture;
using global::Windows.Graphics.DirectX;
using global::Windows.Graphics.DirectX.Direct3D11;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage.Streams;

namespace Athlon.Agent.CuaHelper;

/// <summary>
/// Captures one window's own pixels, occluded or not.
///
/// The host used to capture a desktop rectangle, which is why the Computer Use preview and the
/// model's screenshots showed whatever window happened to be on top — usually the agent shell
/// itself — instead of the application being operated. Raising the target window fixed the picture
/// but stole the user's focus and covered their work.
///
/// Windows Graphics Capture renders the window (DWM keeps composited frames for obscured windows)
/// and never touches z-order or focus. PrintWindow(PW_RENDERFULLCONTENT) covers machines where WGC
/// is unavailable, and both are read-only: nothing here activates, restores or resizes the target.
/// </summary>
internal static class WindowCapture
{
    private const int DwmExtendedFrameBounds = 9;
    private const uint PwRenderFullContent = 0x00000002;

    /// <summary>PNG bytes plus the window geometry they correspond to.</summary>
    public sealed record CapturedWindow(
        byte[] ImageBytes,
        string MimeType,
        int PixelWidth,
        int PixelHeight,
        int Left,
        int Top,
        int Width,
        int Height,
        string Via);

    public static CapturedWindow Capture(long hwnd, int timeoutMs)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle))
        {
            throw new InvalidOperationException("The window handle is no longer valid.");
        }

        if (IsIconic(handle))
        {
            // A minimized window has no composited frames; say so instead of returning a black image.
            throw new InvalidOperationException("The window is minimized and cannot be captured.");
        }

        var bounds = ReadBounds(handle);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new InvalidOperationException("The window has no usable size.");
        }

        var failures = new List<string>();
        if (GraphicsCaptureSession.IsSupported())
        {
            try
            {
                var (bytes, width, height) = CaptureWithGraphicsCaptureAsync(handle, timeoutMs)
                    .GetAwaiter()
                    .GetResult();
                return new CapturedWindow(bytes, "image/png", width, height, bounds.Left, bounds.Top, bounds.Width, bounds.Height, "graphics-capture");
            }
            catch (Exception ex)
            {
                failures.Add($"graphics-capture: {ex.Message}");
            }
        }
        else
        {
            failures.Add("graphics-capture: unsupported on this system");
        }

        try
        {
            var (bytes, width, height) = CaptureWithPrintWindow(handle, bounds);
            return new CapturedWindow(bytes, "image/png", width, height, bounds.Left, bounds.Top, bounds.Width, bounds.Height, "print-window");
        }
        catch (Exception ex)
        {
            failures.Add($"print-window: {ex.Message}");
        }

        throw new InvalidOperationException(
            $"Window capture failed ({string.Join("; ", failures)}).");
    }

    private static async Task<(byte[] Bytes, int Width, int Height)> CaptureWithGraphicsCaptureAsync(
        IntPtr hwnd,
        int timeoutMs)
    {
        using var device = CreateCaptureDevice();
        var item = CreateItemForWindow(hwnd);
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("The window has no usable capture size.");
        }

        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        session.StartCapture();

        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < Math.Max(500, timeoutMs))
        {
            if (IsIconic(hwnd))
            {
                throw new InvalidOperationException("The window was minimized during capture.");
            }

            using var frame = pool.TryGetNextFrame();
            if (frame is not null)
            {
                var content = frame.ContentSize;
                if (content.Width != size.Width || content.Height != size.Height)
                {
                    throw new InvalidOperationException("The window size changed during capture.");
                }

                using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask().ConfigureAwait(false);
                return await EncodePngAsync(bitmap).ConfigureAwait(false);
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        throw new InvalidOperationException("No capture frame arrived before the deadline.");
    }

    private static async Task<(byte[] Bytes, int Width, int Height)> EncodePngAsync(SoftwareBitmap bitmap)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder
            .CreateAsync(global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream)
            .AsTask()
            .ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask().ConfigureAwait(false);

        var bytes = new byte[checked((int)stream.Size)];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)bytes.Length).AsTask().ConfigureAwait(false);
        reader.ReadBytes(bytes);
        return (bytes, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    /// <summary>
    /// PrintWindow fallback. PW_RENDERFULLCONTENT is what makes DirectComposition-hosted surfaces —
    /// Chromium/WebView2 clients such as the OA software — render into the bitmap instead of black.
    /// </summary>
    private static (byte[] Bytes, int Width, int Height) CaptureWithPrintWindow(IntPtr hwnd, NativeRect bounds)
    {
        var windowDc = GetWindowDC(hwnd);
        if (windowDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to acquire the window device context.");
        }

        var memoryDc = CreateCompatibleDC(windowDc);
        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            if (memoryDc == IntPtr.Zero)
            {
                throw new InvalidOperationException("Unable to allocate a capture device context.");
            }

            bitmap = CreateCompatibleBitmap(windowDc, bounds.Width, bounds.Height);
            if (bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("Unable to allocate the capture bitmap.");
            }

            previous = SelectObject(memoryDc, bitmap);
            if (!PrintWindow(hwnd, memoryDc, PwRenderFullContent))
            {
                throw new InvalidOperationException("PrintWindow refused to render the window.");
            }

            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return (stream.ToArray(), source.PixelWidth, source.PixelHeight);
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

            ReleaseDC(hwnd, windowDc);
        }
    }

    private static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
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
            // Modern .NET has no WindowsRuntimeMarshal HSTRING helpers; create the class name the
            // WinRT way so the activation factory can be requested for one window.
            var typeName = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(
                WindowsCreateString(typeName, typeName.Length, out className));
            var interopIid = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, in interopIid, out factory));
            var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            Marshal.ThrowExceptionForHR(factory.CreateForWindow(hwnd, in itemIid, out itemPointer));
            return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(itemPointer);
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

    private static IDirect3DDevice CreateCaptureDevice()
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
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3dDevice, ref dxgiDeviceIid, out dxgiDevice));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out winrtDevice));
            return (IDirect3DDevice)Marshal.GetObjectForIUnknown(winrtDevice);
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

    private static NativeRect ReadBounds(IntPtr hwnd)
    {
        // DWM extended frame bounds match what the user sees; GetWindowRect includes the invisible
        // resize border on Windows 11 and would shift every screenshot pixel a few units.
        if (DwmGetWindowAttribute(hwnd, DwmExtendedFrameBounds, out var extended, Marshal.SizeOf<NativeRect>()) == 0
            && extended.Right > extended.Left
            && extended.Bottom > extended.Top)
        {
            return extended;
        }

        if (!GetWindowRect(hwnd, out var rect))
        {
            throw new InvalidOperationException("Unable to read the window bounds.");
        }

        return rect;
    }

    private const uint RoInitMultithreaded = 1;
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const uint D3dDriverTypeHardware = 1;
    private const uint D3d11CreateDeviceBgraSupport = 0x20;
    private const uint D3d11SdkVersion = 7;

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
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;

        public int Height => Bottom - Top;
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
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hwnd);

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

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr deviceContext, uint flags);
}
