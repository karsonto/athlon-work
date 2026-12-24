namespace Athlon.Agent.Core.Tools;

/// <summary>
/// Named tool surfaces shared by Room/Teams catalogs, prompt gates, and advertisement budget.
/// Prefer these over parallel string arrays when tools are renamed or merged.
/// </summary>
public static class ToolSurfaceGroups
{
    public static readonly IReadOnlyList<string> WorkspaceFileTools =
    [
        ToolNames.FileList,
        ToolNames.FileRead,
        ToolNames.FileWrite,
        ToolNames.FileEdit,
        ToolNames.ApplyPatch,
        ToolNames.GrepFiles,
        ToolNames.GlobFiles
    ];

    /// <summary>Default Team Worker allow-list base (file tools only; shell is opt-in).</summary>
    public static readonly IReadOnlyList<string> WorkerSafeTools = WorkspaceFileTools;

    /// <summary>Teams UI selectable catalog (WorkerSafe + shell).</summary>
    public static readonly IReadOnlyList<string> TeamsCatalogTools =
    [
        ..WorkspaceFileTools,
        ToolNames.ExecuteCommand
    ];

    public static readonly IReadOnlyList<string> BrowserTools =
    [
        ToolNames.BrowserTabs,
        ToolNames.BrowserNavigate,
        ToolNames.BrowserScreenshot,
        ToolNames.BrowserGetPageInfo,
        ToolNames.BrowserAriaQuery,
        ToolNames.BrowserAriaInteract,
        ToolNames.BrowserWaitForAria,
        ToolNames.BrowserDevTools,
        ToolNames.BrowserRecording
    ];

    public static readonly IReadOnlyList<string> TerminalTools =
    [
        ToolNames.TerminalOpen,
        ToolNames.TerminalSendInput,
        ToolNames.TerminalRead
    ];

    public static readonly IReadOnlyList<string> McpGatewayTools =
    [
        ToolNames.McpSearch,
        ToolNames.McpDescribe,
        ToolNames.McpCall,
        ToolNames.McpRefreshCatalog
    ];

    /// <summary>Room profile catalog (workspace + browser + room_share_file).</summary>
    public static readonly IReadOnlyList<string> RoomCatalogTools =
    [
        ..WorkspaceFileTools,
        ToolNames.ExecuteCommand,
        ..BrowserTools,
        ToolNames.RoomShareFile
    ];

    public static readonly IReadOnlyList<string> ComputerUseTools =
    [
        ToolNames.Cua,
        ToolNames.CuaApiReference,
        ToolNames.CuaReset
    ];

    public static bool Contains(IReadOnlyList<string> group, string name) =>
        group.Any(entry => string.Equals(entry, name, StringComparison.OrdinalIgnoreCase));
}
