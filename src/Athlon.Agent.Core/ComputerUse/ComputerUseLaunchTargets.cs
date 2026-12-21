namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Resolves a human app name into something <c>Process.Start</c> can launch without SendInput.
///
/// Computer Use exclusive mode has no shell tool, and system pointer input is off by default — so
/// "打开 Edge" used to mean clicking the taskbar and then failing with
/// <see cref="ComputerUseErrorCodes.SystemInputBlocked"/>. Launching by executable name fixes that
/// without taking over the user's mouse.
/// </summary>
public static class ComputerUseLaunchTargets
{
    /// <summary>
    /// Maps a free-form name to a file name (or shell verb target) plus optional arguments and the
    /// process name to watch for after launch.
    /// </summary>
    public static bool TryResolve(
        string request,
        out string fileName,
        out string? arguments,
        out string processHint) =>
        TryResolve(request, out fileName, out arguments, out processHint, out _);

    /// <inheritdoc cref="TryResolve(string, out string, out string?, out string)"/>
    public static bool TryResolve(
        string request,
        out string fileName,
        out string? arguments,
        out string processHint,
        out bool forceNewWindow)
    {
        fileName = string.Empty;
        arguments = null;
        processHint = string.Empty;
        forceNewWindow = false;

        if (string.IsNullOrWhiteSpace(request))
        {
            return false;
        }

        var trimmed = request.Trim().Trim('"');

        // Absolute / relative path to an executable: launch as-is.
        if (LooksLikePath(trimmed))
        {
            fileName = trimmed;
            processHint = Path.GetFileNameWithoutExtension(trimmed);
            forceNewWindow = IsChromiumFamily(processHint);
            if (forceNewWindow && string.IsNullOrWhiteSpace(arguments))
            {
                arguments = ChromiumNewWindowArgs;
            }

            return true;
        }

        if (TryResolveKnownAlias(trimmed, out fileName, out arguments, out processHint, out forceNewWindow))
        {
            return true;
        }

        // Bare executable name on PATH ("notepad", "calc", "msedge").
        // Intentionally separate from known aliases: getApp/findApps must not treat every Chinese
        // title or product name as an executable that then requires an exact process match.
        if (!trimmed.Contains(' ', StringComparison.Ordinal)
            && !trimmed.Contains('\\', StringComparison.Ordinal))
        {
            fileName = trimmed;
            processHint = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrWhiteSpace(processHint))
            {
                processHint = fileName;
            }

            forceNewWindow = IsChromiumFamily(processHint);
            if (forceNewWindow)
            {
                arguments = ChromiumNewWindowArgs;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves only the curated alias table (edge, steam, notepad, …), not arbitrary PATH tokens.
    /// Window matching uses this so "Steam" / "灵枢" stay title queries instead of fake executables.
    /// </summary>
    public static bool TryResolveKnownAlias(
        string request,
        out string fileName,
        out string? arguments,
        out string processHint) =>
        TryResolveKnownAlias(request, out fileName, out arguments, out processHint, out _);

    /// <inheritdoc cref="TryResolveKnownAlias(string, out string, out string?, out string)"/>
    public static bool TryResolveKnownAlias(
        string request,
        out string fileName,
        out string? arguments,
        out string processHint,
        out bool forceNewWindow)
    {
        fileName = string.Empty;
        arguments = null;
        processHint = string.Empty;
        forceNewWindow = false;

        if (string.IsNullOrWhiteSpace(request))
        {
            return false;
        }

        var key = NormalizeKey(request.Trim().Trim('"'));
        if (!Aliases.TryGetValue(key, out var alias))
        {
            return false;
        }

        fileName = alias.FileName;
        arguments = alias.Arguments;
        processHint = alias.ProcessHint;
        forceNewWindow = alias.ForceNewWindow;

        // Steam is often installed outside Program Files; prefer a resolved .exe when we can find one.
        if (processHint.Equals("steam", StringComparison.OrdinalIgnoreCase)
            && TryFindSteamExecutable(out var steamPath))
        {
            fileName = steamPath;
        }

        return true;
    }

    /// <summary>
    /// Chromium aliases must match the browser's main process only. Other aliases (Steam, Firefox,
    /// Notepad) may match a titled helper window such as <c>steamwebhelper</c>.
    /// </summary>
    public static bool RequiresMainProcessMatch(string? processHint) =>
        IsChromiumFamily(processHint);

    /// <summary>
    /// True when <paramref name="processName"/> is the browser's main process for
    /// <paramref name="processHint"/> — not a WebView2 host or other sibling.
    ///
    /// Matching "edge" with a substring used to pick <c>msedgewebview2</c> (Athlon's own shell and
    /// many apps embed it), so launchApp reported "already running" while no Edge window existed.
    /// </summary>
    public static bool IsMainProcess(string? processName, string? processHint)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(processHint))
        {
            return false;
        }

        var name = StripExe(processName);
        if (name.Contains("webview", StringComparison.OrdinalIgnoreCase)
            || name.Contains("crashpad", StringComparison.OrdinalIgnoreCase)
            || name.Contains("gpu-process", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hint = StripExe(processHint);
        return name.Equals(hint, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Chromium needs an explicit new-window flag when startup boost already owns the process.</summary>
    public const string ChromiumNewWindowArgs = "--new-window about:blank";

    /// <summary>True for Edge/Chrome/Brave/Chromium process hints.</summary>
    public static bool IsChromiumFamily(string? processHint)
    {
        if (string.IsNullOrWhiteSpace(processHint))
        {
            return false;
        }

        var name = StripExe(processHint);
        return name.Equals("msedge", StringComparison.OrdinalIgnoreCase)
            || name.Equals("chrome", StringComparison.OrdinalIgnoreCase)
            || name.Equals("brave", StringComparison.OrdinalIgnoreCase)
            || name.Equals("chromium", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Locates Steam's launcher when it is not on PATH. Checks the Valve registry key first, then
    /// common install folders. Returns false when nothing is installed — launch then falls through
    /// to the unresolved/start-failure path with a clear hint.
    /// </summary>
    public static bool TryFindSteamExecutable(out string path)
    {
        path = string.Empty;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (key?.GetValue("SteamPath") is string steamPath
                    && !string.IsNullOrWhiteSpace(steamPath))
                {
                    var candidate = Path.Combine(steamPath.Replace('/', '\\'), "steam.exe");
                    if (File.Exists(candidate))
                    {
                        path = candidate;
                        return true;
                    }
                }
            }
            catch
            {
                // Registry access can fail in locked-down environments; fall through to folder probes.
            }
        }

        foreach (var candidate in SteamInstallCandidates())
        {
            if (File.Exists(candidate))
            {
                path = candidate;
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> SteamInstallCandidates()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam",
            "steam.exe");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Steam",
            "steam.exe");
        yield return @"D:\Steam\steam.exe";
        yield return @"D:\steam\Steam.exe";
        yield return @"E:\Steam\steam.exe";
        yield return @"E:\steam\Steam.exe";
    }

    private static string StripExe(string value) =>
        value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? value[..^4]
            : value;

    private static bool LooksLikePath(string value) =>
        value.Contains('\\', StringComparison.Ordinal)
        || value.Contains('/', StringComparison.Ordinal)
        || value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeKey(string value)
    {
        var chars = value.ToLowerInvariant().ToCharArray();
        var written = 0;
        foreach (var c in chars)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars[written++] = c;
            }
        }

        return new string(chars, 0, written);
    }

    private static readonly Dictionary<string, Alias> Aliases = new(StringComparer.Ordinal)
    {
        // --new-window: Edge/Chrome startup boost leaves msedge.exe running with no browser frame;
        // a bare Process.Start then does nothing visible. about:blank forces a real top-level window.
        ["edge"] = new("msedge", ChromiumNewWindowArgs, "msedge", ForceNewWindow: true),
        ["microsoftedge"] = new("msedge", ChromiumNewWindowArgs, "msedge", ForceNewWindow: true),
        ["msedge"] = new("msedge", ChromiumNewWindowArgs, "msedge", ForceNewWindow: true),
        ["chrome"] = new("chrome", ChromiumNewWindowArgs, "chrome", ForceNewWindow: true),
        ["googlechrome"] = new("chrome", ChromiumNewWindowArgs, "chrome", ForceNewWindow: true),
        ["firefox"] = new("firefox", null, "firefox"),
        ["notepad"] = new("notepad", null, "notepad"),
        ["calc"] = new("calc", null, "CalculatorApp"),
        ["calculator"] = new("calc", null, "CalculatorApp"),
        ["explorer"] = new("explorer", null, "explorer"),
        ["cmd"] = new("cmd", null, "cmd"),
        ["powershell"] = new("powershell", null, "powershell"),
        ["wt"] = new("wt", null, "WindowsTerminal"),
        ["terminal"] = new("wt", null, "WindowsTerminal"),
        ["code"] = new("code", null, "Code"),
        ["vscode"] = new("code", null, "Code"),
        // Steam's visible UI is often steamwebhelper; processHint stays "steam" so launch reuse and
        // window matching can accept both steam.exe and steamwebhelper via WindowQuery.
        ["steam"] = new("steam", null, "steam"),
        ["steamlibrary"] = new("steam", null, "steam"),
    };

    private readonly record struct Alias(
        string FileName,
        string? Arguments,
        string ProcessHint,
        bool ForceNewWindow = false);
}
