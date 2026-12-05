using System.Windows;

namespace Athlon.Agent.App;

/// <summary>Shared layout sizes so split-pane chrome lines up.</summary>
public static class AppLayoutMetrics
{
    /// <summary>Height of the editor tab strip and chat session toolbar (must match).</summary>
    public const double SplitPaneHeaderHeight = 56;

    /// <summary>Custom window caption strip (minimize / maximize / close only).</summary>
    public const double WindowChromeHeight = 32;

    /// <summary>Hit target width of a caption control (Cursor-style compact).</summary>
    public const double WindowCaptionButtonWidth = 30;

    /// <summary>Hit target height of a caption control.</summary>
    public const double WindowCaptionButtonHeight = 32;

    /// <summary>Hover pill corner radius for caption controls.</summary>
    public static readonly CornerRadius WindowCaptionButtonCornerRadius = new(5);

    /// <summary>
    /// Outer main-window corner radius (restored/normal state). Cleared when maximized
    /// so the frame sits flush in the monitor work area.
    /// </summary>
    public const double MainWindowCornerRadiusValue = 12;

    /// <summary><see cref="MainWindowCornerRadiusValue"/> as <see cref="CornerRadius"/>.</summary>
    public static readonly CornerRadius MainWindowCornerRadius =
        new(MainWindowCornerRadiusValue);

    /// <summary>Caption glyph size when using text-based window icons.</summary>
    public const double WindowCaptionIconFontSize = 10;

    /// <summary>Per-panel header height (sidebar, chat, context).</summary>
    public const double PanelHeaderHeight = 56;

    /// <summary><see cref="WindowChromeHeight"/> as <see cref="GridLength"/> for row definitions.</summary>
    public static readonly GridLength WindowChromeRowHeight = new(WindowChromeHeight);

    /// <summary><see cref="PanelHeaderHeight"/> as <see cref="GridLength"/> for row definitions.</summary>
    public static readonly GridLength PanelHeaderRowHeight = new(PanelHeaderHeight);

    /// <summary>Gap between scrollbars and adjacent content.</summary>
    public const double ScrollBarGutter = 6;

    /// <summary>Hit target width/height of column/row splitters.</summary>
    public const double SplitterHitSize = 12;

    /// <summary>
    /// Left inset for HWND hosts in the context sidebar (Browser WebView2 / Terminal)
    /// so they do not cover the leading column splitter hit target.
    /// </summary>
    public static readonly Thickness ContextSidebarHwndLeftInset = new(SplitterHitSize, 0, 0, 0);

    /// <summary>
    /// Max content width for the chat composer (used with 85% column layout). Kept equal to
    /// <c>--chat-column-max</c> in Assets/Chat/chat-shell.css so the timeline and composer share edges.
    /// </summary>
    public const double ComposerMaxContentWidth = 860;

    /// <summary>Composer width for the empty-state centered hero (DeepSeek-like card).</summary>
    public const double ComposerEmptyMaxContentWidth = 880;

    /// <summary>Minimum text-area height inside the empty-state composer card.</summary>
    public const double ComposerEmptyTextMinHeight = 64;

    /// <summary>Codex-like main workspace card corner radius (uniform, all four corners).</summary>
    public const double MainWorkspaceCardCornerRadiusValue = 12;

    /// <summary><see cref="MainWorkspaceCardCornerRadiusValue"/> as <see cref="CornerRadius"/>.</summary>
    public static readonly CornerRadius MainWorkspaceCardCornerRadius =
        new(MainWorkspaceCardCornerRadiusValue);

    /// <summary>
    /// Main workspace card inset. All sides 0 — card is flush to the column;
    /// rounded corners still reveal <c>Brush.AppBackground</c> in the crescents.
    /// </summary>
    public static readonly Thickness MainWorkspaceCardMargin = new(0);

    /// <summary>Inset of the visible splitter line inside the hit target.</summary>
    public const double SplitterLineInset = 0;
}

/// <summary>Min/max/default sizes for resizable shell panes.</summary>
public static class UiLayoutConstraints
{
    public const double ContextSidebarMinWidth = 220;
    public const double ContextSidebarMaxWidth = 960;
    public const double ContextSidebarDefaultWidth = 320;
    public const double ContextSidebarCollapseDragThreshold = 200;

    public const double NavigationSidebarMinWidth = 180;
    public const double NavigationSidebarMaxWidth = 480;
    public const double NavigationSidebarDefaultWidth = 280;

    public const double EditorPaneMinWidth = 280;
    public const double EditorPaneMaxWidth = 1200;
    public const double EditorPaneDefaultWidth = 480;

    public const double ComposerMinHeight = 120;
    public const double ComposerMaxHeight = 420;
    public const double ComposerDefaultHeight = 168;
}
