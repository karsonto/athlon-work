namespace Athlon.Agent.Core.Tools;

/// <summary>
/// Caps the advertised tool schema to <see cref="ToolAdvertisementLimits.MaxAdvertisedTools"/>
/// while preferring core coding / active-surface tools over secondary ones.
/// </summary>
public static class ToolAdvertisementBudget
{
    public static IReadOnlyList<ToolDefinition> Cap(
        IReadOnlyList<ToolDefinition> tools,
        int max = ToolAdvertisementLimits.MaxAdvertisedTools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        if (max < 1 || tools.Count <= max)
        {
            return tools;
        }

        // Stable order among keepers: original relative order, drop lowest priority first.
        var ranked = tools
            .Select((tool, index) => (tool, index, priority: Priority(tool.Name)))
            .OrderByDescending(x => x.priority)
            .ThenBy(x => x.index)
            .Take(max)
            .OrderBy(x => x.index)
            .Select(x => x.tool)
            .ToArray();
        return ranked;
    }

    /// <summary>Higher keeps first when over budget.</summary>
    internal static int Priority(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return 0;
        }

        if (ToolSurfaceGroups.Contains(ToolSurfaceGroups.McpGatewayTools, name)
            || name.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase))
        {
            // Gateway tools are the overflow valve for large MCP catalogs.
            return string.Equals(name, ToolNames.McpSearch, StringComparison.OrdinalIgnoreCase) ? 88
                : string.Equals(name, ToolNames.McpCall, StringComparison.OrdinalIgnoreCase) ? 87
                : string.Equals(name, ToolNames.McpDescribe, StringComparison.OrdinalIgnoreCase) ? 86
                : 70;
        }

        if (ToolSurfaceGroups.Contains(ToolSurfaceGroups.WorkspaceFileTools, name))
        {
            return 100;
        }

        if (string.Equals(name, ToolNames.ExecuteCommand, StringComparison.OrdinalIgnoreCase))
        {
            return 98;
        }

        if (ToolSurfaceGroups.Contains(ToolSurfaceGroups.ComputerUseTools, name))
        {
            return 95;
        }

        if (string.Equals(name, ToolNames.AskUser, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ToolNames.TodoWrite, StringComparison.OrdinalIgnoreCase))
        {
            return 92;
        }

        if (string.Equals(name, ToolNames.BrowserNavigate, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ToolNames.BrowserTabs, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ToolNames.TerminalOpen, StringComparison.OrdinalIgnoreCase))
        {
            return 90;
        }

        if (ToolSurfaceGroups.Contains(ToolSurfaceGroups.BrowserTools, name))
        {
            return 85;
        }

        if (ToolSurfaceGroups.Contains(ToolSurfaceGroups.TerminalTools, name))
        {
            return 84;
        }

        return name.ToLowerInvariant() switch
        {
            "subagent" or "team_dispatch" or "team_plan" or "team_submit_result" => 80,
            "knowledge_search" or "memory" or "load_skill_through_path" or "session" => 75,
            "team_progress" or "team_memory" or "team_report_result" or "team_collect"
                or "team_list_members" or "team_create_subtask" or "team_redispatch"
                or "team_ask_user" or "team_cancel_subtask" => 72,
            "room_share_file" => 70,
            "publish_plan" or "diagnose_logs" => 40,
            _ => 50
        };
    }
}
