using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Keeps Athlon's own floating Computer Use chrome out of every capture.
///
/// The monitor is topmost and now repaints continuously, so a desktop capture would find it in front
/// of the target on essentially every frame — and a mirror showing the desktop would then contain
/// itself, recursing into an unreadable tunnel. Excluding the window at the compositor level is what
/// makes a live mirror possible at all: hiding and re-showing around each capture (what
/// <see cref="ComputerUseCaptureGate"/> does when explicitly enabled) cannot keep up with a live
/// picture and reads to the user as the monitor flickering shut.
///
/// <c>WDA_EXCLUDEFROMCAPTURE</c> also means the model can never be handed a picture of Athlon's own
/// chrome and asked to click it, which <see cref="Athlon.Agent.Core.ComputerUse.ComputerUseSelfChrome"/>
/// only guarded on the targeting side.
/// </summary>
public static class ComputerUseCaptureExclusion
{
    /// <summary>Excludes the window from capture without hiding it. Best effort.</summary>
    /// <returns>True when the compositor accepted the exclusion.</returns>
    public static bool Exclude(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            return SetWindowDisplayAffinity(handle, WdaExcludeFromCapture);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows 10 builds before 2004 have no WDA_EXCLUDEFROMCAPTURE. The monitor stays
            // visible to captures, which is the pre-existing behaviour, so this is not fatal.
            return false;
        }
    }

    private const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
