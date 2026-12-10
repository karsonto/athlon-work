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

        if (name.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase))
        {
            // Gateway tools are the overflow valve for large MCP catalogs.
            return string.Equals(name, "mcp_search", StringComparison.OrdinalIgnoreCase) ? 88
                : string.Equals(name, "mcp_call", StringComparison.OrdinalIgnoreCase) ? 87
                : string.Equals(name, "mcp_describe", StringComparison.OrdinalIgnoreCase) ? 86
                : 70;
        }

        return name.ToLowerInvariant() switch
        {
            "file_read" or "file_write" or "file_edit" or "apply_patch"
                or "file_list" or "grep_files" or "glob_files" => 100,
            "execute_command" => 98,
            "ask_user" or "todo_write" => 92,
            "browser_navigate" or "terminal_open" => 90,
            "browser_aria_query" or "browser_aria_interact" or "browser_wait_for_aria"
                or "browser_devtools" or "browser_screenshot" or "browser_get_page_info" => 85,
            "terminal_send_input" or "terminal_read" => 84,
            "subagent" or "team_dispatch" or "team_plan" or "team_submit_result" => 80,
            "knowledge_search" or "memory" or "load_skill_through_path" or "session" => 75,
            "team_progress" or "team_memory" or "team_report_result" or "team_collect"
                or "team_list_members" or "team_create_subtask" or "team_redispatch"
                or "team_ask_user" or "team_cancel_subtask" => 72,
            "room_share_file" => 70,
            "publish_plan" or "diagnose_logs" => 40,
            "computer_observe" or "computer_interact" or "computer_wait" => 95,
            _ => 50
        };
    }
}
