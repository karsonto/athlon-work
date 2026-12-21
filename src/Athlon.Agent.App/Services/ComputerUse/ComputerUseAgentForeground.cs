using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Puts the Athlon main shell back on top after Computer Use touches another app.
///
/// Launching Edge/Chrome via ShellExecute steals the foreground; window-targeted capture does not
/// need that, but Windows leaves the browser covering 灵枢 until something forces the shell back.
/// </summary>
internal static class ComputerUseAgentForeground
{
    public static void BringMainWindowToFront()
    {
        var main = Application.Current?.MainWindow;
        if (main is null)
        {
            return;
        }

        void Act()
        {
            try
            {
                if (!main.IsVisible)
                {
                    main.Show();
                }

                if (main.WindowState == WindowState.Minimized)
                {
                    main.WindowState = WindowState.Normal;
                }

                var hwnd = new WindowInteropHelper(main).EnsureHandle();
                if (hwnd == IntPtr.Zero)
                {
                    return;
                }

                ForceForeground(hwnd);
            }
            catch (InvalidOperationException)
            {
                // Dispatcher shut down.
            }
        }

        var dispatcher = main.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            Act();
        }
        else
        {
            dispatcher.Invoke(Act);
        }
    }

    /// <summary>
    /// Brings an arbitrary top-level HWND to the foreground so SendInput lands on it (CEF / games
    /// ignore posted messages; the first system click otherwise activates whatever sits under the
    /// cursor — often Athlon's own shell).
    /// </summary>
    public static void BringHandleToFront(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        var handle = new IntPtr(hwnd);
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            ForceForeground(handle);
            return;
        }

        if (dispatcher.CheckAccess())
        {
            ForceForeground(handle);
        }
        else
        {
            dispatcher.Invoke(() => ForceForeground(handle));
        }
    }

    /// <summary>
    /// Same AttachThreadInput dance the helper uses for activateWindow — plain SetForegroundWindow
    /// is refused when the browser just took focus.
    /// </summary>
    private static void ForceForeground(IntPtr handle)
    {
        var foreground = GetForegroundWindow();
        if (foreground == handle)
        {
            return;
        }

        var foregroundThread = foreground == IntPtr.Zero
            ? 0u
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool attachFlag);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
