namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Applications that should stay behind the user's work whenever possible.
///
/// Browsers (Edge especially) often ignore posted messages, which used to fall through to
/// <c>SendInput</c> / <c>activate</c> and yank the desktop. Prefer accessibility and background
/// channels for these processes; never bring them forward by default.
/// </summary>
public static class ComputerUseBackgroundApps
{
    /// <summary>
    /// True when activating or system-clicking this process would typically steal the user's
    /// foreground. Matching is substring-based so "msedgewebview2" and similar hosts count too.
    /// </summary>
    public static bool PreferStayBackground(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        return ContainsAny(
            processName,
            "msedge",
            "chrome",
            "firefox",
            "brave",
            "opera",
            "vivaldi",
            "chromium");
    }

    private static bool ContainsAny(string processName, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (processName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
