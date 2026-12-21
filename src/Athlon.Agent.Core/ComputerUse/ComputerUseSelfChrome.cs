namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Athlon's own Computer Use floating UI (monitor / overlay).
///
/// Selecting it as a target confuses the mode name with an application window, and window-targeted
/// capture of that preview is never useful. Listing it invites the model to operate Athlon's own
/// chrome instead of the real app.
/// </summary>
public static class ComputerUseSelfChrome
{
    /// <summary>
    /// Window title shared by the floating monitor and the overlay
    /// (<c>ComputerUse_MenuStart</c> resource). Kept as a constant because Core cannot read App
    /// localization resources, and both shipped locales use this English string.
    /// </summary>
    public const string WindowTitle = "Computer Use";

    /// <summary>Process name of the Athlon desktop host that owns the chrome windows.</summary>
    public const string HostProcessName = "Athlon.Agent.App";

    public static bool MatchesTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title)
        && title.Trim().Equals(WindowTitle, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesHostProcess(string? processName) =>
        !string.IsNullOrWhiteSpace(processName)
        && processName.Contains(HostProcessName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the request names Athlon itself rather than a real target app.
    ///
    /// Any window owned by <see cref="HostProcessName"/> is refused — including the localized shell
    /// title — because operating Athlon from Computer Use is never the user's task. A bare
    /// <see cref="WindowTitle"/> match still counts when the process is omitted.
    /// </summary>
    public static bool IsTarget(string? windowTitle, string? processName) =>
        MatchesHostProcess(processName) || MatchesTitle(windowTitle);

    public static string RejectionMessage { get; } =
        "That window belongs to Athlon itself (Computer Use monitor or the main shell), not a target application.";

    public static string RejectionHint { get; } =
        "Call cua with method=listWindows and select a real application window "
        + "(for example Steam, Edge, or the app the user asked about). Do not target Athlon.";
}
