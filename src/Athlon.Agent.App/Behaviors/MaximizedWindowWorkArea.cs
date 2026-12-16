using System.Windows;

namespace Athlon.Agent.App.Behaviors;

/// <summary>
/// Keeps borderless maximized windows inside the monitor work area (above the taskbar),
/// so bottom chrome such as the sidebar account bar stays visible.
/// </summary>
/// <remarks>
/// Implementation lives in <see cref="WindowWorkArea"/> (also fits restored windows on
/// small screens where <c>MinHeight</c> would otherwise extend under the taskbar).
/// </remarks>
internal static class MaximizedWindowWorkArea
{
    public static void Attach(Window window) => WindowWorkArea.Attach(window);
}
