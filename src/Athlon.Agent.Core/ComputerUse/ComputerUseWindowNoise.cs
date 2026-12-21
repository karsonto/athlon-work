namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Top-level windows that look like apps in EnumWindows but are never useful Computer Use targets.
///
/// Edge routinely exposes tip / IME host frames (<c>HintWnd</c>, <c>Sogou_TSF_UI</c>, …) under the
/// <c>msedge</c> process. Selecting those as the "Edge window" made getState fail while the real
/// browser was absent — and Prefer-smallest title matching made such tips win whenever they shared
/// a substring with a broader query.
/// </summary>
public static class ComputerUseWindowNoise
{
    private static readonly HashSet<string> ExactTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "HintWnd",
        "MSCTFIME UI",
        "Default IME",
        "GDI+ Window",
        "OleMainThreadWndName",
        "CiceroUIWndFrame",
        "SysFader",
        "UIRibbonDockTop",
        "UIRibbonDockBottom",
        "Chrome_MessageWindow",
        "Chrome_SystemMessageWindow",
        "MS Edge DWrite Font Cache",
        "Sogou_TSF_UI",
        "QQPinyin_TSF_UI",
        "TF_FloatingLangBar_WndTitle",
    };

    private static readonly string[] Prefixes =
    [
        "Sogou_",
        "QQPinyin_",
        "Microsoft.IME.",
        "Chrome_WidgetWin_0",
        "GDI+",
        "IME_",
        "TSF_",
    ];

    private static readonly string[] Suffixes =
    [
        "_TSF_UI",
        "_IME_UI",
        "_LangBar",
    ];

    /// <summary>Minimum client area (px²) before a window counts as a real app frame.</summary>
    public const int MinUsefulArea = 200 * 200;

    public static bool IsNoiseTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        var trimmed = title.Trim();
        if (ExactTitles.Contains(trimmed))
        {
            return true;
        }

        foreach (var prefix in Prefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var suffix in Suffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Underscore-heavy internal HWND names (Sogou_TSF_UI, Foo_Bar_UI) with no spaces are almost
        // never a user-facing browser/document title.
        if (trimmed.Contains('_', StringComparison.Ordinal)
            && !trimmed.Contains(' ', StringComparison.Ordinal)
            && trimmed.Length <= 40
            && trimmed.Contains("UI", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>True when the helper-reported size is too small to be a usable app window.</summary>
    public static bool IsTinyFrame(int width, int height) =>
        width > 0
        && height > 0
        && (long)width * height < MinUsefulArea;

    /// <summary>
    /// Whether this window should be hidden from getApp / listWindows / launchApp matching.
    /// </summary>
    public static bool ShouldHideFromSelection(string? title, int width = 0, int height = 0) =>
        IsNoiseTitle(title) || IsTinyFrame(width, height);
}
