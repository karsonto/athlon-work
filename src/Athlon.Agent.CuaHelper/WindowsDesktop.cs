using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Athlon.Agent.CuaHelper;

/// <summary>
/// Native window operations owned by the helper process. The host keeps its UI thread; everything
/// that walks the desktop happens here.
/// </summary>
internal static class WindowsDesktop
{
    private const int SwRestore = 9;
    private const uint GaRoot = 2;

    public sealed record WindowInfo(
        long Hwnd,
        string Title,
        string ProcessName,
        int ProcessId,
        int X,
        int Y,
        int Width,
        int Height,
        bool IsForeground,
        bool IsVisible);

    /// <summary>
    /// Enumerates top-level windows.
    ///
    /// <paramref name="includeMinimized"/> also returns windows that are hidden or minimized to the
    /// tray. That matters because the client a user asks to "open" is often already running in
    /// exactly that state, and filtering it out made it unreachable —— activation needs its hwnd.
    /// </summary>
    public static IReadOnlyList<WindowInfo> ListWindows(bool foregroundOnly, bool includeMinimized = false)
    {
        var foreground = GetForegroundWindow();
        var results = new List<WindowInfo>();

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == IntPtr.Zero)
            {
                return true;
            }

            var isVisible = IsWindowVisible(hwnd);
            var isMinimized = IsIconic(hwnd) || !isVisible;
            if (isMinimized && !includeMinimized)
            {
                return true;
            }

            if (GetAncestor(hwnd, GaRoot) != hwnd)
            {
                return true;
            }

            var title = ReadTitle(hwnd);
            if (title.Length == 0)
            {
                return true;
            }

            if (foregroundOnly && hwnd != foreground)
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            var (processName, actualPid) = ReadProcessIdentity((int)pid);
            var bounds = ReadBounds(hwnd);

            results.Add(new WindowInfo(
                hwnd.ToInt64(),
                title,
                processName,
                actualPid,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                hwnd == foreground,
                isVisible));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    /// <summary>Brings a window to the foreground. Returns false when Windows refuses the request.</summary>
    public static bool ActivateWindow(long hwnd)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle))
        {
            return false;
        }

        if (IsIconic(handle))
        {
            ShowWindow(handle, SwRestore);
        }

        if (SetForegroundWindow(handle))
        {
            return true;
        }

        // Windows only honours SetForegroundWindow for the foreground process; the helper is a
        // separate process, so fall back to a synthetic focus that still raises the window.
        SendMessageTimeout(handle, 0x0007 /* WM_SETFOCUS */, IntPtr.Zero, IntPtr.Zero, 0, 200, out _);
        return GetForegroundWindow() == handle;
    }

    private static string ReadTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new StringBuilder(length + 1);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString().Trim();
    }

    private static (string ProcessName, int Pid) ReadProcessIdentity(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return (process.ProcessName, pid);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (string.Empty, pid);
        }
    }

    private static (int X, int Y, int Width, int Height) ReadBounds(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
        {
            return (0, 0, 0, 0);
        }

        return (rect.Left, rect.Top, Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hwnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out IntPtr result);
}
