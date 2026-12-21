using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.App.Services.ComputerUse;

public sealed record ComputerUseCapturedDesktop(
    byte[] ImageBytes,
    int Left,
    int Top,
    int Width,
    int Height,
    double DpiScale,
    int CursorX,
    int CursorY,
    int ImageWidth,
    int ImageHeight,
    string MimeType,
    string? Via = null);

public sealed record ComputerUseDisplayState(
    int Left,
    int Top,
    int Width,
    int Height,
    double DpiScale,
    int CursorX,
    int CursorY);

/// <summary>Virtual-screen bounds of one monitor, in physical desktop pixels.</summary>
public readonly record struct ComputerUseMonitorBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

public sealed class ComputerUseCaptureService(
    AppSettings settings,
    ComputerUseMonitorFeed? monitorFeed = null)
{
    private readonly ComputerUseSettings _settings = settings.ComputerUse;

    public ComputerUseCapturedDesktop CaptureCursorMonitor()
    {
        if (!GetCursorPos(out var cursor))
        {
            throw new InvalidOperationException("Unable to read the cursor position.");
        }

        return CaptureAt(cursor.X, cursor.Y);
    }

    /// <summary>
    /// Captures the monitor addressed by its position in the virtual-screen monitor list. Lets the
    /// model pick a display explicitly instead of relying on where the user's cursor happens to be.
    /// </summary>
    public ComputerUseCapturedDesktop CaptureMonitorIndex(int index)
    {
        var monitor = EnumerateMonitors();
        if (index < 0 || index >= monitor.Count)
        {
            throw new InvalidOperationException(
                $"monitor_index {index} is out of range; {monitor.Count} monitor(s) detected.");
        }

        var bounds = monitor[index];
        return CaptureRect(
            bounds.Left,
            bounds.Top,
            bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top,
            ResolveDpiScale(MonitorFromPoint(new NativePoint { X = bounds.Left, Y = bounds.Top }, MonitorDefaultToNearest)),
            null,
            null);
    }

    /// <summary>Captures an arbitrary desktop rectangle (used for window-scoped observation).</summary>
    public ComputerUseCapturedDesktop CaptureRect(
        int left,
        int top,
        int width,
        int height,
        double dpiScale,
        int? cursorX,
        int? cursorY)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("The requested capture rectangle is empty.");
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to acquire the desktop device context.");
        }

        var memoryDc = CreateCompatibleDC(screenDc);
        if (memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            throw new InvalidOperationException("Unable to allocate the desktop capture device context.");
        }

        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("Unable to allocate the desktop capture bitmap.");
            }

            previous = SelectObject(memoryDc, bitmap);
            if (!BitBlt(
                    memoryDc,
                    0,
                    0,
                    width,
                    height,
                    screenDc,
                    left,
                    top,
                    SourceCopy | CaptureBlt))
            {
                throw new InvalidOperationException("Desktop capture failed.");
            }

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();

            var encoded = ComputerUseScreenshotEncoder.Encode(
                source,
                width,
                height,
                new ComputerUseScreenshotOptions(
                    _settings.ScreenshotMaxLongestEdge,
                    _settings.ScreenshotJpegQuality));

            // Feed the floating monitor with the exact frame the model is about to reason from.
            // Optional so unit tests and headless callers keep constructing the service directly.
            monitorFeed?.Publish(encoded.Bytes);
            var cursor = GetCursorPos(out var current) ? current : default;
            return new ComputerUseCapturedDesktop(
                encoded.Bytes,
                left,
                top,
                width,
                height,
                dpiScale,
                cursorX ?? cursor.X,
                cursorY ?? cursor.Y,
                encoded.ImageWidth,
                encoded.ImageHeight,
                encoded.MimeType,
                ComputerUseCaptureSources.Desktop);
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
    /// Wraps pixels that were rendered from the target window itself into the record the observation
    /// expects.
    ///
    /// A window-rendered frame already shows the operated application, so the desktop rectangle it
    /// occupies is only used for coordinate mapping. The preview is fed here too, which is what makes
    /// the floating monitor show the application instead of whichever window happens to be on top.
    /// </summary>
    public ComputerUseCapturedDesktop CaptureWindowFrame(
        byte[] imageBytes,
        int left,
        int top,
        int width,
        int height,
        double dpiScale,
        int? cursorX,
        int? cursorY)
    {
        if (imageBytes.Length == 0 || width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("The captured window frame is empty.");
        }

        var source = Decode(imageBytes);
        var encoded = ComputerUseScreenshotEncoder.Encode(
            source,
            width,
            height,
            new ComputerUseScreenshotOptions(
                _settings.ScreenshotMaxLongestEdge,
                _settings.ScreenshotJpegQuality));

        monitorFeed?.Publish(encoded.Bytes);
        var cursor = GetCursorPos(out var current) ? current : default;
        return new ComputerUseCapturedDesktop(
            encoded.Bytes,
            left,
            top,
            width,
            height,
            dpiScale,
            cursorX ?? cursor.X,
            cursorY ?? cursor.Y,
            encoded.ImageWidth,
            encoded.ImageHeight,
            encoded.MimeType,
            ComputerUseCaptureSources.Window);
    }

    private static BitmapSource Decode(byte[] imageBytes)
    {
        using var stream = new MemoryStream(imageBytes, writable: false);
        var frame = BitmapFrame.Create(
            stream,
            BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    /// <summary>Monitor rectangles in virtual-screen order; used for <c>monitor_index</c> targeting.</summary>
    public static IReadOnlyList<ComputerUseMonitorBounds> EnumerateMonitors()
    {
        var monitors = new List<ComputerUseMonitorBounds>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                monitors.Add(new ComputerUseMonitorBounds(
                    info.Monitor.Left,
                    info.Monitor.Top,
                    info.Monitor.Right,
                    info.Monitor.Bottom));
            }

            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    /// <summary>Bounds of the monitor containing the point, without capturing it.</summary>
    public static bool TryGetMonitorBoundsAt(int x, int y, out ComputerUseMonitorBounds bounds)
    {
        var monitor = MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                bounds = new ComputerUseMonitorBounds(
                    info.Monitor.Left,
                    info.Monitor.Top,
                    info.Monitor.Right,
                    info.Monitor.Bottom);
                return true;
            }
        }

        bounds = default;
        return false;
    }

    /// <summary>
    /// Resolves a window by its native handle.
    ///
    /// The title route re-finds a window by substring and the process route re-identifies it by name;
    /// both are inferences that can quietly pick the wrong window or none at all. A caller that
    /// already has a handle — from <c>listWindows</c>, <c>activate</c>, or any window it just drove —
    /// names the window exactly, so the observation cannot drift onto a different one. Visibility is
    /// deliberately not required: a covered window is still the right target, and refusing it here
    /// was what pushed observations back onto the cursor monitor, i.e. onto the agent's own shell.
    ///
    /// <para>
    /// A minimized window has no usable frame and reports <c>false</c>, because the callers render
    /// the window instead of a desktop rectangle and a minimized window renders as nothing. Callers
    /// distinguish that case from an invalid handle with <see cref="TryGetWindowRect"/>'s sibling
    /// <see cref="IsWindowMinimized"/>.
    /// </para>
    /// </summary>
    public static bool TryGetWindowBoundsByHandle(
        long handle,
        out ComputerUseMonitorBounds bounds,
        out IntPtr windowHandle)
    {
        bounds = default;
        windowHandle = IntPtr.Zero;

        if (handle == 0)
        {
            return false;
        }

        var window = new IntPtr(handle);
        if (!IsWindow(window) || IsIconic(window))
        {
            return false;
        }

        if (!TryGetWindowRect(window, out var rect)
            || rect.Right <= rect.Left
            || rect.Bottom <= rect.Top)
        {
            return false;
        }

        bounds = new ComputerUseMonitorBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
        windowHandle = window;
        return true;
    }

    /// <summary>Whether a native handle names a window that exists but is minimized.</summary>
    public static bool IsWindowMinimized(long handle) =>
        handle != 0 && IsWindow(new IntPtr(handle)) && IsIconic(new IntPtr(handle));

    /// <summary>Reads the top-level window title for identity checks (self-chrome rejection).</summary>
    public static bool TryGetWindowTitle(IntPtr window, out string title)
    {
        title = string.Empty;
        if (window == IntPtr.Zero || !IsWindow(window))
        {
            return false;
        }

        var length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return false;
        }

        var buffer = new StringBuilder(length + 1);
        if (GetWindowText(window, buffer, buffer.Capacity) <= 0)
        {
            return false;
        }

        title = buffer.ToString();
        return !string.IsNullOrWhiteSpace(title);
    }

    /// <summary>Process name for the window's owning process, when the PID is still alive.</summary>
    public static bool TryGetProcessName(IntPtr window, out string processName)
    {
        processName = string.Empty;
        if (window == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(window, out var processId);
        var pid = unchecked((int)processId);
        processName = ResolveProcessNameSafely(pid);
        return !string.IsNullOrWhiteSpace(processName);
    }

    /// <summary>
    /// Resolves a visible top-level window by title substring (optionally narrowed by process name).
    /// Targeting a window lets the agent work on a specific app without the user first bringing it
    /// to the foreground, which was the only way to steer Computer Use before.
    /// </summary>
    public static bool TryFindWindowBounds(
        string title,
        string? processName,
        out ComputerUseMonitorBounds bounds,
        out IntPtr handle)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            bounds = default;
            handle = IntPtr.Zero;
            return false;
        }

        // Noise titles (HintWnd, IME, …) are never the app the model meant — fall through to the
        // process-sized search when a process name is available instead of Prefer-smallest tip HWND.
        if (ComputerUseWindowNoise.IsNoiseTitle(title))
        {
            if (!string.IsNullOrWhiteSpace(processName)
                && TryFindLargestWindowByProcess(processName!, out bounds, out handle))
            {
                return true;
            }

            bounds = default;
            handle = IntPtr.Zero;
            return false;
        }

        // Captured into locals because an out parameter cannot be written from inside the callback.
        var found = false;
        var bestArea = long.MaxValue;
        var bestBounds = default(ComputerUseMonitorBounds);
        var bestHandle = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window))
            {
                return true;
            }

            var length = GetWindowTextLength(window);
            if (length <= 0)
            {
                return true;
            }

            var buffer = new StringBuilder(length + 1);
            if (GetWindowText(window, buffer, buffer.Capacity) <= 0)
            {
                return true;
            }

            var windowTitle = buffer.ToString();
            if (ComputerUseWindowNoise.IsNoiseTitle(windowTitle))
            {
                return true;
            }

            if (windowTitle.IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(processName)
                && !MatchesProcess(window, processName!))
            {
                return true;
            }

            if (!TryGetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return true;
            }

            var area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
            if (ComputerUseWindowNoise.IsTinyFrame(rect.Right - rect.Left, rect.Bottom - rect.Top))
            {
                return true;
            }

            // Prefer the smallest *useful* matching window: a title substring often also matches a
            // taskbar/owned host window wrapping the real frame, but tip HWNDs are already excluded.
            if (area < bestArea)
            {
                bestArea = area;
                bestBounds = new ComputerUseMonitorBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
                bestHandle = window;
                found = true;
            }

            return true;
        }, IntPtr.Zero);

        bounds = bestBounds;
        handle = bestHandle;
        return found;
    }

    /// <summary>
    /// Largest visible top-level window owned by <paramref name="processName"/>, skipping tip/IME
    /// noise. Used when the model latched onto a junk title (HintWnd) but the real app is running.
    /// </summary>
    public static bool TryFindLargestWindowByProcess(
        string processName,
        out ComputerUseMonitorBounds bounds,
        out IntPtr handle)
    {
        bounds = default;
        handle = IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var found = false;
        var bestArea = 0L;
        var bestBounds = default(ComputerUseMonitorBounds);
        var bestHandle = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window))
            {
                return true;
            }

            if (!MatchesProcess(window, processName))
            {
                return true;
            }

            if (TryGetWindowTitle(window, out var title) && ComputerUseWindowNoise.IsNoiseTitle(title))
            {
                return true;
            }

            if (!TryGetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return true;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (ComputerUseWindowNoise.IsTinyFrame(width, height))
            {
                return true;
            }

            var area = (long)width * height;
            if (area > bestArea)
            {
                bestArea = area;
                bestBounds = new ComputerUseMonitorBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
                bestHandle = window;
                found = true;
            }

            return true;
        }, IntPtr.Zero);

        bounds = bestBounds;
        handle = bestHandle;
        return found;
    }

    private static bool MatchesProcess(IntPtr window, string processName)
    {
        try
        {
            _ = GetWindowThreadProcessId(window, out var processId);
            if (processId == 0)
            {
                return false;
            }

            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            return ComputerUseWindowQuery.MatchesProcessName(process.ProcessName, processName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Finds a top-level window that matches title/process but is minimized or otherwise not a
    /// capturable frame (tray / cloaked). Used after the visible search fails so the host can emit
    /// <c>window_minimized</c> with a <c>show</c> hint instead of a dead-end miss list.
    /// </summary>
    public static bool TryFindNonCapturableMatchingWindow(
        string? title,
        string? processName,
        out long hwnd,
        out string matchedTitle,
        out string matchedProcess,
        out bool isMinimized)
    {
        hwnd = 0;
        matchedTitle = string.Empty;
        matchedProcess = string.Empty;
        isMinimized = false;

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var found = false;
        var bestMinimized = false;
        var bestHwnd = 0L;
        var bestTitle = string.Empty;
        var bestProcess = string.Empty;
        // Prefer minimized (still "owned" by the user) over fully hidden; among equals prefer a
        // titled match over process-only.
        var bestScore = -1;

        EnumWindows((window, _) =>
        {
            var iconic = IsIconic(window);
            var visible = IsWindowVisible(window);
            // Visible + not iconic is the capturable path; skip those here.
            if (visible && !iconic)
            {
                return true;
            }

            var length = GetWindowTextLength(window);
            string windowTitle;
            if (length > 0)
            {
                var buffer = new StringBuilder(length + 1);
                if (GetWindowText(window, buffer, buffer.Capacity) <= 0)
                {
                    return true;
                }

                windowTitle = buffer.ToString();
            }
            else
            {
                windowTitle = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(windowTitle) && ComputerUseWindowNoise.IsNoiseTitle(windowTitle))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(processName) && !MatchesProcess(window, processName!))
            {
                return true;
            }

            var titleHits = !string.IsNullOrWhiteSpace(title)
                && !string.IsNullOrWhiteSpace(windowTitle)
                && windowTitle.IndexOf(title!, StringComparison.OrdinalIgnoreCase) >= 0;

            if (!string.IsNullOrWhiteSpace(title))
            {
                // Title asked: require a substring hit, or a blank-titled process match (tray hosts).
                if (!titleHits
                    && !(string.IsNullOrWhiteSpace(windowTitle) && !string.IsNullOrWhiteSpace(processName)))
                {
                    return true;
                }
            }
            else if (string.IsNullOrWhiteSpace(processName))
            {
                return true;
            }

            GetWindowThreadProcessId(window, out var processId);
            var pid = unchecked((int)processId);
            var process = ResolveProcessNameSafely(pid);
            var score = (iconic ? 2 : 1)
                + (!string.IsNullOrWhiteSpace(windowTitle) ? 2 : 0)
                + (titleHits ? 2 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                bestHwnd = window.ToInt64();
                bestTitle = windowTitle;
                bestProcess = process;
                bestMinimized = iconic;
                found = true;
            }

            return true;
        }, IntPtr.Zero);

        if (!found)
        {
            return false;
        }

        hwnd = bestHwnd;
        matchedTitle = bestTitle;
        matchedProcess = bestProcess;
        isMinimized = bestMinimized;
        return true;
    }

    /// <summary>
    /// Restores a minimized / tray-matched window so a subsequent visible search can capture it.
    /// The caller already named this app as the observe target; leaving it iconic only produced
    /// <c>window_not_found</c> miss lists of unrelated shells.
    /// </summary>
    public static bool TryRestoreMatchingWindow(string? title, string? processName, out long hwnd)
    {
        hwnd = 0;
        if (!TryFindNonCapturableMatchingWindow(
                title,
                processName,
                out hwnd,
                out _,
                out _,
                out _))
        {
            return false;
        }

        return TryRestoreWindowHandle(hwnd);
    }

    /// <summary>SW_RESTORE on a known hwnd (no-op when the handle is gone).</summary>
    public static bool TryRestoreWindowHandle(long hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        var window = new IntPtr(hwnd);
        if (!IsWindow(window))
        {
            return false;
        }

        // SW_RESTORE un-minimizes; SW_SHOWNOACTIVATE alone leaves iconic frames unrestored.
        _ = ShowWindow(window, SwRestore);
        return true;
    }

    /// <summary>One visible top-level window, as reported to a caller that failed to find its target.</summary>
    public sealed record ComputerUseWindowInfo(
        long Hwnd,
        string Title,
        string ProcessName,
        int ProcessId);

    /// <summary>
    /// Lists the visible top-level windows, so a failed window lookup can name the candidates.
    ///
    /// "No visible window matching 'OA'" is a dead end: the model cannot tell a typo from a
    /// minimized app from a window that is merely titled differently, so it retries variations of
    /// the same guess. Returning the real titles turns that blind search into one corrective edit.
    /// </summary>
    public static IReadOnlyList<ComputerUseWindowInfo> ListVisibleWindows(int limit = 60)
    {
        var windows = new List<ComputerUseWindowInfo>();
        EnumWindows((IntPtr window, IntPtr lParam) =>
        {
            if (windows.Count >= limit)
            {
                return false;
            }

            if (!IsWindowVisible(window) || IsIconic(window))
            {
                return true;
            }

            var length = GetWindowTextLength(window);
            if (length <= 0)
            {
                return true;
            }

            var buffer = new StringBuilder(length + 1);
            if (GetWindowText(window, buffer, buffer.Capacity) <= 0)
            {
                return true;
            }

            var title = buffer.ToString();
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            GetWindowThreadProcessId(window, out var processId);
            var pid = unchecked((int)processId);
            windows.Add(new ComputerUseWindowInfo(
                window.ToInt64(),
                title,
                ResolveProcessNameSafely(pid),
                pid));
            return true;
        }, IntPtr.Zero);

        return windows;
    }

    private static string ResolveProcessNameSafely(int processId)
    {
        if (processId == 0)
        {
            return string.Empty;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool TryGetWindowRect(IntPtr window, out NativeRect rect)
    {
        if (GetWindowRect(window, out var native))
        {
            // DwmGetWindowAttribute returns the visible frame; GetWindowRect includes the invisible
            // resize border on Windows 10+, which would shift every captured element by a few pixels.
            if (DwmGetWindowAttribute(window, DwmExtendedFrameBounds, out var extended, Marshal.SizeOf<NativeRect>()) == 0
                && extended.Right > extended.Left
                && extended.Bottom > extended.Top)
            {
                rect = extended;
                return true;
            }

            rect = native;
            return true;
        }

        rect = default;
        return false;
    }

    public ComputerUseCapturedDesktop CaptureAt(int x, int y)
    {
        var resolved = ResolveAt(x, y);
        var bounds = resolved.Bounds;
        return CaptureRect(
            bounds.Left,
            bounds.Top,
            resolved.State.Width,
            resolved.State.Height,
            resolved.State.DpiScale,
            resolved.State.CursorX,
            resolved.State.CursorY);
    }

    public ComputerUseDisplayState ProbeAt(int x, int y) => ResolveAt(x, y).State;

    /// <summary>DPI scale of the monitor at a point, without capturing anything.</summary>
    public static double ProbeDpiScaleAt(int x, int y)
    {
        var monitor = MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNearest);
        return monitor == IntPtr.Zero ? 1 : ResolveDpiScale(monitor);
    }

    public ulong CaptureSignatureAt(int x, int y)
    {
        var display = ResolveAt(x, y).State;
        if (!TryCaptureSignatureRect(display.Left, display.Top, display.Width, display.Height, out var hash))
        {
            throw new InvalidOperationException("Unable to sample desktop pixels.");
        }

        return hash;
    }

    /// <summary>
    /// Sparse hash of one rectangle. False when the rectangle is empty or the desktop DC cannot be
    /// read, so a change-check can fall through to a full capture instead of failing the observe.
    /// </summary>
    public bool TryCaptureSignatureRect(int left, int top, int width, int height, out ulong signature)
    {
        const int columns = 24;
        const int rows = 14;
        const ulong offset = 14695981039346656037;
        const ulong prime = 1099511628211;

        signature = 0;
        if (width <= 1 || height <= 1)
        {
            return false;
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var hash = offset;
            var validSamples = 0;
            for (var row = 0; row < rows; row++)
            {
                var sampleY = top + Math.Clamp((row * height + height / 2) / rows, 0, height - 1);
                for (var column = 0; column < columns; column++)
                {
                    var sampleX = left + Math.Clamp((column * width + width / 2) / columns, 0, width - 1);
                    var color = GetPixel(screenDc, sampleX, sampleY);
                    if (color == InvalidColor)
                    {
                        continue;
                    }

                    validSamples++;
                    // Sparse, quantized samples ignore tiny rendering noise without paying
                    // for another full BitBlt + JPEG encode.
                    hash = (hash ^ (color & 0xF0)) * prime;
                    hash = (hash ^ ((color >> 8) & 0xF0)) * prime;
                    hash = (hash ^ ((color >> 16) & 0xF0)) * prime;
                }
            }

            if (validSamples == 0)
            {
                return false;
            }

            signature = hash;
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static ResolvedDisplay ResolveAt(int x, int y)
    {
        if (!GetCursorPos(out var cursor))
        {
            cursor = new NativePoint { X = x, Y = y };
        }

        var probe = new NativePoint { X = x, Y = y };
        var monitor = MonitorFromPoint(probe, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to resolve the active monitor.");
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            throw new InvalidOperationException("Unable to read monitor bounds.");
        }

        var bounds = info.Monitor;
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("The active monitor has invalid bounds.");
        }

        return new ResolvedDisplay(
            bounds,
            new ComputerUseDisplayState(
                bounds.Left,
                bounds.Top,
                width,
                height,
                ResolveDpiScale(monitor),
                cursor.X,
                cursor.Y));
    }

    private static double ResolveDpiScale(IntPtr monitor)
    {
        try
        {
            return GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0
                ? Math.Max(1, dpiX / 96d)
                : 1;
        }
        catch (DllNotFoundException)
        {
            return 1;
        }
        catch (EntryPointNotFoundException)
        {
            return 1;
        }
    }

    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint InvalidColor = 0xFFFFFFFF;
    private const int SourceCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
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
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    private sealed record ResolvedDisplay(
        NativeRect Bounds,
        ComputerUseDisplayState State);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr deviceContext, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr deviceContext,
        IntPtr clipRect,
        MonitorEnumProc callback,
        IntPtr data);

    private delegate bool WindowEnumProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    private const uint DwmExtendedFrameBounds = 9;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr window,
        uint attribute,
        out NativeRect value,
        int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr deviceContext, int x, int y);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr deviceContext, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr handle);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr destination,
        int xDestination,
        int yDestination,
        int width,
        int height,
        IntPtr source,
        int xSource,
        int ySource,
        int rasterOperation);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        IntPtr monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);
}
