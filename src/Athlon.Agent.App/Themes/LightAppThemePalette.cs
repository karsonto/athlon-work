using System.Windows.Media;

namespace Athlon.Agent.App.Themes;

/// <summary>Light palette: Codex-leaning shell surfaces + report/html slate accents.</summary>
public static class LightAppThemePalette
{
    public static AppThemePalette Create() => new()
    {
        Kind = AppThemeKind.Light,
        Chrome = CreateChrome(),
        Teams = CreateTeams(),
        Editor = CreateEditor(),
        FileIcons = CreateFileIcons(),
    };

    /// <summary>
    /// SaaS slate + solid blue/teal (Stripe/Linear lineage). No violet, no gradients.
    /// Matches <c>design/agent-teams/teams-config.html</c> light tokens.
    /// </summary>
    private static UiTeamsColors CreateTeams() => new()
    {
        Accent = C("#2563EB"),
        AccentHover = C("#1D4ED8"),
        AccentSoft = Ca(0x14, "#2563EB"),
        Leader = C("#1D4ED8"),
        LeaderSoft = Ca(0x14, "#1D4ED8"),
        Worker = C("#0F766E"),
        WorkerSoft = Ca(0x14, "#0F766E"),
        Success = C("#059669"),
        SuccessSoft = Ca(0x1F, "#059669"),
        Warn = C("#D97706"),
        WarnSoft = Ca(0x1F, "#D97706"),
        Error = C("#DC2626"),
        ErrorSoft = Ca(0x1F, "#DC2626"),
        ErrorBorder = C("#FCA5A5"),
        AvatarLeader = C("#1D4ED8"),
        AvatarWorker = C("#0F766E"),
        OrgPreview = C("#F8FAFC"),
    };

    private static UiChromeColors CreateChrome() => new()
    {
        // Cursor-like zinc light — flat white / zinc-50
        AppBackground = C("#F4F4F5"),
        Chrome = C("#FFFFFF"),
        Panel = C("#FFFFFF"),
        PanelAlt = C("#F4F4F5"),
        Composer = C("#FFFFFF"),
        ComposerBorder = C("#E4E4E7"),
        Border = C("#E4E4E7"),
        BorderHover = C("#D4D4D8"),
        // Text — zinc ramp: body #18181B, secondary #52525B, subtle #71717A
        Text = C("#18181B"),
        TextSecondary = C("#52525B"),
        SubtleText = C("#71717A"),
        DisabledText = C("#A1A1AA"),
        DisabledBackground = C("#E4E4E7"),
        // Accent — solid product blue (aligned with Teams / Skill Hub)
        Accent = C("#2563EB"),
        AccentHover = C("#1D4ED8"),
        AccentActive = C("#1E40AF"),
        AccentSubtle = Ca(0x1F, "#2563EB"),
        ModeAgentBg = C("#EFF6FF"),
        ModeAgentBorder = C("#2563EB"),
        ModeAgentForeground = C("#18181B"),
        ModeCodingBg = C("#F7F3EB"),
        ModeCodingBorder = C("#B8956C"),
        ModeCodingForeground = C("#18181B"),
        ModeAskBg = C("#F0FDF4"),
        ModeAskBorder = C(ReportHtmlLightColors.Green600),
        ModeAskForeground = C("#18181B"),
        ModePlanBg = C("#EFF6FF"),
        ModePlanBorder = C("#3B82F6"),
        ModePlanForeground = C("#18181B"),
        ModeDebugBg = C(ReportHtmlLightColors.Rose50),
        ModeDebugBorder = C(ReportHtmlLightColors.Rose600),
        ModeDebugForeground = C("#18181B"),
        ModeTeamsBg = C("#ECFEFF"),
        ModeTeamsBorder = C("#0891B2"),
        ModeTeamsForeground = C("#18181B"),
        SurfaceHover = C("#F4F4F5"),
        SurfaceActive = C("#E4E4E7"),
        UserBubble = C("#F4F4F5"),
        UserBubbleOpacity = 1,
        AssistantBubble = C("#FFFFFF"),
        Success = C(ReportHtmlLightColors.Green600),
        SuccessSubtle = Ca(0x1F, ReportHtmlLightColors.Green600),
        OnSuccess = C("#FFFFFF"),
        Danger = C(ReportHtmlLightColors.Rose600),
        DangerHover = C(ReportHtmlLightColors.Rose700),
        ErrorSubtle = Ca(0x1F, ReportHtmlLightColors.Rose600),
        Warning = C(ReportHtmlLightColors.Amber500),
        WarningSubtle = Ca(0x1F, ReportHtmlLightColors.Amber500),
        // Navigation — neutral zinc active (no blue tint)
        NavActiveBg = C("#E4E4E7"),
        ToolThinkingBorder = C("#E4E4E7"),
        ToolThinkingBg = C("#F4F4F5"),
        ToolThinkingText = C("#52525B"),
        ToolSuccessBorder = C(ReportHtmlLightColors.Green200),
        ToolSuccessBg = C(ReportHtmlLightColors.Green50),
        ToolSuccessText = C(ReportHtmlLightColors.Green700),
        ToolFailureBorder = C(ReportHtmlLightColors.Rose200),
        ToolFailureBg = C(ReportHtmlLightColors.Rose50),
        ToolFailureText = C(ReportHtmlLightColors.Rose700),
        HoverNeutral = C("#F4F4F5"),
        HoverNeutralAlt = C("#E4E4E7"),
        HoverActive = C("#E4E4E7"),
        HoverTool = C("#F4F4F5"),
        HoverToolPressed = C("#E4E4E7"),
        HoverSurface = C("#F4F4F5"),
        HoverSurfacePressed = C("#E4E4E7"),
        SelectionActive = C("#DBEAFE"),
        SelectionInactive = C("#F4F4F5"),
        SelectionBorder = C("#2563EB"),
        AtCompletionSkillBadgeBg = C("#EFF6FF"),
        AtCompletionSkillBadgeBorder = C("#BFDBFE"),
        AtCompletionSkillBadgeText = C("#1E40AF"),
        AtCompletionFileBadgeBg = C("#F4F4F5"),
        AtCompletionFileBadgeBorder = C("#E4E4E7"),
        AtCompletionFileBadgeText = C("#71717A"),
        AtCompletionMcpBadgeBg = C(ReportHtmlLightColors.Green50),
        AtCompletionMcpBadgeBorder = C(ReportHtmlLightColors.Green200),
        AtCompletionMcpBadgeText = C(ReportHtmlLightColors.Green700),
        AtCompletionCommandBadgeBg = Ca(0x1F, ReportHtmlLightColors.Amber500),
        AtCompletionCommandBadgeBorder = C("#FCD34D"),
        AtCompletionCommandBadgeText = C("#92400E"),
        CodeBackground = C("#F4F4F5"),
        CodeBackgroundAlt = C("#FAFAFA"),
        CodeForeground = C("#18181B"),
        CodeBorder = C("#E4E4E7"),
        CodeHighlightBlue = C("#2563EB"),
        TableBorder = C("#D4D4D8"),
        MenuBackground = C("#FFFFFF"),
        MenuHover = C("#F4F4F5"),
        ToastBackground = C("#FFFFFF"),
        ToastBorder = C("#E4E4E7"),
        PreviewContentBackground = Colors.White,
        ScrollThumb = C("#A1A1AA"),
        ScrollThumbOpacity = 0.55,
        ChatBackgroundTop = C("#FFFFFF"),
        ChatBackgroundBottom = C("#FFFFFF"),
    };

    private static EditorThemeColors CreateEditor() => new()
    {
        Background = C(ReportHtmlLightColors.White),
        DefaultText = C(ReportHtmlLightColors.Slate900),
        LineNumber = C(ReportHtmlLightColors.Slate500),
        SelectionBackground = C("#ADD6FF"),
        SelectionForeground = C(ReportHtmlLightColors.Slate900),
        CurrentLineBackground = Color.FromArgb(0x33, 0xBA, 0xE6, 0xFD),
        Link = C(ReportHtmlLightColors.Indigo600),
        SyntaxTokenColors = EditorSyntaxColorMaps.CreateLight(),
        BoldSyntaxTokenNames = EditorSyntaxColorMaps.BoldTokenNames,
    };

    private static WorkspaceFileIconThemeColors CreateFileIcons() => new()
    {
        Placeholder = C(ReportHtmlLightColors.Slate400),
        Folder = C("#8A8A8A"),
        File = C("#616161"),
        CSharp = C("#519ABA"),
        Project = C("#8B5CF6"),
        Solution = C("#5A5A5A"),
        Markdown = C("#519ABA"),
        Json = C("#9A8B00"),
        Xml = C("#E37933"),
        Html = C("#E34C26"),
        Css = C("#42A5F5"),
        JavaScript = C("#B58900"),
        TypeScript = C("#3178C6"),
        Python = C("#3572A5"),
        Shell = C(ReportHtmlLightColors.Indigo600),
        Git = C("#F05032"),
        Yaml = C("#CB171E"),
        Docker = C("#2496ED"),
        Image = C("#A371F7"),
        MsBuild = C("#D97706"),
        Config = C("#767676"),
    };

    private static Color C(string hex) => AppThemeColor.FromHex(hex);

    private static Color Ca(byte alpha, string hex)
    {
        var rgb = AppThemeColor.FromHex(hex);
        return Color.FromArgb(alpha, rgb.R, rgb.G, rgb.B);
    }
}
