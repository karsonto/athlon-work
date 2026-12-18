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
    private const int SwShowNoActivate = 4;

    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmChar = 0x0102;
    private const int MkLButton = 0x0001;
    private const int MkRButton = 0x0002;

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

    /// <summary>
    /// Puts a window above its peers without making it the foreground window.
    ///
    /// This is the difference between "the agent is working on that window" and "the agent took my
    /// desktop": the target becomes visible, every other window keeps its z-order relationship with
    /// the agent's own UI, and the user's caret stays where it was.
    /// </summary>
    public static bool ShowNoActivate(long hwnd)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle))
        {
            return false;
        }

        if (IsIconic(handle))
        {
            ShowWindowAsync(handle, SwShowNoActivate);
        }

        return SetWindowPos(
            handle,
            HwndTop,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }

    /// <summary>
    /// Posts a click into a window's queue instead of injecting it at the cursor.
    ///
    /// <paramref name="screenX"/>/<paramref name="screenY"/> are desktop pixels; the window's own
    /// client origin is subtracted here because posted messages carry client coordinates. Posting
    /// bypasses the foreground rule SendInput obeys, at the price of some applications ignoring
    /// synthetic messages — callers treat a false return as "this app needs the foreground".
    /// </summary>
    public static bool PostClick(long hwnd, int screenX, int screenY, bool rightButton)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle))
        {
            return false;
        }

        var point = new Point { X = screenX, Y = screenY };
        if (!ScreenToClient(handle, ref point))
        {
            return false;
        }

        var packed = MakeLParam(point.X, point.Y);
        var button = rightButton ? MkRButton : MkLButton;
        return PostMessage(handle, WmMouseMove, IntPtr.Zero, (IntPtr)packed)
            && PostMessage(handle, rightButton ? WmRButtonDown : WmLButtonDown, (IntPtr)button, (IntPtr)packed)
            && PostMessage(handle, rightButton ? WmRButtonUp : WmLButtonUp, IntPtr.Zero, (IntPtr)packed);
    }

    /// <summary>
    /// Posts characters to a window, one WM_CHAR each, so typing does not need the foreground.
    ///
    /// The message lands on the window's own focused control, which is only meaningful when the
    /// target application already gave that control focus. Applications with custom text stacks
    /// (Chromium canvases among them) may drop these; a false or partially applied result is the
    /// caller's signal to fall back to foreground input.
    /// </summary>
    public static bool PostText(long hwnd, string text)
    {
        var handle = new IntPtr(hwnd);
        if (handle == IntPtr.Zero || !IsWindow(handle) || string.IsNullOrEmpty(text))
        {
            return false;
        }

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsHighSurrogate(character) && index + 1 < text.Length)
            {
                if (!PostMessage(handle, WmChar, (IntPtr)char.ConvertToUtf32(character, text[index + 1]), (IntPtr)1))
                {
                    return false;
                }

                index++;
                continue;
            }

            if (!PostMessage(handle, WmChar, (IntPtr)character, (IntPtr)1))
            {
                return false;
            }
        }

        return true;
    }

    private static int MakeLParam(int x, int y) => ((y & 0xFFFF) << 16) | (x & 0xFFFF);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hwnd, ref Point point);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
