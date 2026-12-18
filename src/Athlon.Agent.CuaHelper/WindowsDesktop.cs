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
    /// Outcome of an activation attempt. <paramref name="ForegroundTitle"/> is the window that really
    /// holds the foreground afterwards, so the host can tell the model the truth instead of echoing
    /// back the request.
    /// </summary>
    public sealed record ActivationResult(bool Activated, long ForegroundHwnd, string ForegroundTitle);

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

    /// <summary>
    /// Brings a window to the foreground and reports what actually ended up in front.
    ///
    /// <c>SetForegroundWindow</c> only honours the process that already owns the foreground; the
    /// helper is a separate process, so a plain call usually "succeeds" by returning false while the
    /// old window keeps focus — which is how a run ends up clicking into the agent's own chat. The
    /// fallback borrows the foreground thread's input queue (what Alt+Tab does internally), then
    /// verifies. Callers must treat a false <c>Activated</c> as a failed step, not as a warning.
    /// </summary>
    public static ActivationResult ActivateWindow(long hwnd)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle))
        {
            return Report(handle);
        }

        if (IsIconic(handle))
        {
            ShowWindow(handle, SwRestore);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (GetForegroundWindow() == handle)
            {
                return Report(handle);
            }

            SetForegroundWindow(handle);
            if (GetForegroundWindow() == handle)
            {
                return Report(handle);
            }

            ForceForegroundWithAttachedInput(handle);
            if (GetForegroundWindow() == handle)
            {
                return Report(handle);
            }

            // Some windows refuse until their message loop has pumped a frame after the restore.
            Thread.Sleep(60);
        }

        return Report(handle);
    }

    private static void ForceForegroundWithAttachedInput(IntPtr handle)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero
            ? 0
            : GetWindowThreadProcessId(foreground, out _);
        var currentThread = GetCurrentThreadId();
        var attached = foregroundThread != 0
            && foregroundThread != currentThread
            && AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
            SetActiveWindow(handle);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private static ActivationResult Report(IntPtr handle)
    {
        var foreground = GetForegroundWindow();
        return new ActivationResult(
            foreground != IntPtr.Zero && foreground == handle,
            foreground.ToInt64(),
            foreground == IntPtr.Zero ? string.Empty : ReadTitle(foreground));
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

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool attachFlag);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
