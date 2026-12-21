namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Whether a live window matches a getApp / findApps selector.
///
/// Chromium aliases still require the browser's main process so embedded WebView2 hosts are never
/// mistaken for Edge/Chrome. Every other selector — including Steam, games, and Chinese titles —
/// matches on title or process substring. Treating every bare word as an executable name and then
/// requiring that process made listWindows show "Steam" while getApp("Steam") returned
/// <c>app_not_found</c>.
/// </summary>
public static class ComputerUseWindowQuery
{
    public static bool Matches(string? title, string? processName, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        // msedgewebview2 contains "edge"; never treat it as Microsoft Edge unless the caller asked
        // for a webview host explicitly.
        if (processName is not null
            && processName.Contains("webview", StringComparison.OrdinalIgnoreCase)
            && !query.Contains("webview", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ComputerUseLaunchTargets.TryResolveKnownAlias(
                query,
                out _,
                out _,
                out var processHint)
            && ComputerUseLaunchTargets.RequiresMainProcessMatch(processHint))
        {
            return ComputerUseLaunchTargets.IsMainProcess(processName, processHint);
        }

        if (Contains(title, query) || Contains(processName, query))
        {
            return true;
        }

        // Known non-Chromium aliases (steam, firefox, notepad, …): also match the resolved process
        // hint, so "Steam" latches onto steamwebhelper windows titled Steam and onto steam.exe.
        if (!string.IsNullOrWhiteSpace(processHint)
            && (ComputerUseLaunchTargets.IsMainProcess(processName, processHint)
                || Contains(title, processHint)
                || Contains(processName, processHint)
                || IsRelatedHelperProcess(processName, processHint)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Steam's UI often lives in <c>steamwebhelper</c> while the launcher process is <c>steam</c>.
    /// Chromium helpers are excluded — those must go through the main-process gate above.
    /// </summary>
    public static bool IsRelatedHelperProcess(string? processName, string? processHint)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(processHint))
        {
            return false;
        }

        if (ComputerUseLaunchTargets.RequiresMainProcessMatch(processHint))
        {
            return false;
        }

        var name = NormalizeProcessToken(processName);
        var hint = NormalizeProcessToken(processHint);
        if (name.Length == 0 || hint.Length == 0)
        {
            return false;
        }

        if (name.Contains("webview", StringComparison.OrdinalIgnoreCase)
            || name.Contains("crashpad", StringComparison.OrdinalIgnoreCase)
            || name.Contains("gpu-process", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // steamwebhelper, steamerrorreporter — same product family, still a real Steam surface.
        return name.StartsWith(hint, StringComparison.OrdinalIgnoreCase)
            && name.Length > hint.Length;
    }

    /// <summary>
    /// Whether a live window's process belongs to the filter the caller named.
    ///
    /// Capture used to require <c>windowProcess.Contains(filter)</c> only, so a getApp that
    /// latched onto <c>steamwebhelper</c> could never observe a visible frame owned by
    /// <c>steam</c> — and the reverse only worked by accident when the filter was the shorter
    /// token. Bidirectional related-helper matching closes that gap.
    /// </summary>
    public static bool MatchesProcessName(string? windowProcess, string? filter)
    {
        if (string.IsNullOrWhiteSpace(windowProcess) || string.IsNullOrWhiteSpace(filter))
        {
            return false;
        }

        var name = NormalizeProcessToken(windowProcess);
        var needle = NormalizeProcessToken(filter);
        if (name.Length == 0 || needle.Length == 0)
        {
            return false;
        }

        // Same gate as Matches: msedgewebview2 contains "msedge" / "edge" but is never the browser.
        if (name.Contains("webview", StringComparison.OrdinalIgnoreCase)
            && !needle.Contains("webview", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (name.Equals(needle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsRelatedHelperProcess(name, needle) || IsRelatedHelperProcess(needle, name);
    }

    private static string NormalizeProcessToken(string value)
    {
        var trimmed = value.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }

    private static bool Contains(string? haystack, string needle) =>
        !string.IsNullOrWhiteSpace(haystack)
        && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
