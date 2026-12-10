namespace Athlon.Agent.Core.Tools;

/// <summary>
/// Maps retired tool names onto the current public surface after consolidations.
/// Used by Room/Teams profile migration and any allow-list normalization.
/// </summary>
public static class ToolLegacyAliases
{
    public static readonly IReadOnlyDictionary<string, string> Map =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Browser consolidations
            ["browser_read_aria_tree"] = ToolNames.BrowserAriaQuery,
            ["browser_find_aria_nodes"] = ToolNames.BrowserAriaQuery,
            ["browser_resolve_aria_ref"] = ToolNames.BrowserAriaQuery,
            ["browser_aria_inspect"] = ToolNames.BrowserAriaQuery,
            ["browser_network_list"] = ToolNames.BrowserDevTools,
            ["browser_network_get"] = ToolNames.BrowserDevTools,
            ["browser_console_read"] = ToolNames.BrowserDevTools,
            ["browser_get_cookies"] = ToolNames.BrowserDevTools,

            // Shell consolidation
            ["background_command"] = ToolNames.ExecuteCommand,

            // Memory / session / subagent consolidations
            ["memory_search"] = ToolNames.Memory,
            ["memory_get"] = ToolNames.Memory,
            ["profile_get"] = ToolNames.Memory,
            ["session_history"] = ToolNames.Session,
            ["session_context"] = ToolNames.Session,
            ["session_note_append"] = ToolNames.Session,
            ["session_note_list"] = ToolNames.Session,
            ["request_context_compact"] = ToolNames.Session,
            ["sessions_spawn"] = ToolNames.Subagent,
            ["sessions_yield"] = ToolNames.Subagent,
            ["subagent_run"] = ToolNames.Subagent,
            ["subagent_inspect"] = ToolNames.Subagent
        };

    public static string Resolve(string name) =>
        string.IsNullOrWhiteSpace(name)
            ? name
            : Map.TryGetValue(name, out var replacement) ? replacement : name;

    /// <summary>Rewrite allow-list entries in place, collapsing duplicates after alias resolve.</summary>
    public static void MigrateAllowList(IList<string> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var migrated = new List<string>(tools.Count);
        foreach (var entry in tools)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            var name = Resolve(entry.Trim());
            if (seen.Add(name))
            {
                migrated.Add(name);
            }
        }

        tools.Clear();
        foreach (var name in migrated)
        {
            tools.Add(name);
        }
    }
}
