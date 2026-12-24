using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserTabsTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_tabs",
        "List, create, or select Browser workspace tabs. "
        + "action=list: return tabId, title, url, and isActive for every Browser tab in this session; "
        + "action=new: open a new Browser tab (optional url) and return its tabId; "
        + "action=select: bring one tab to the foreground (requires tabId). "
        + "Pass the returned tabId to browser_navigate, browser_aria_query, browser_aria_interact, "
        + "browser_screenshot, browser_devtools, and the other page tools to operate that tab.",
        ToolSchema.Object()
            .String("action", "Tab action.", required: true, enumValues: ["list", "new", "select"])
            .String("tabId", "Browser tab id from action=list. Required for action=select.", minLength: 1)
            .String("url", "Optional URL for action=new. Same forms as browser_navigate url.")
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            var action = invocation.Arguments.GetString("action")?.Trim();
            switch (action)
            {
                case "list":
                {
                    var tabs = await host.ListTabsAsync(ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"{tabs.Count} Browser tab(s)",
                        JsonElementFormatter.SerializeForDisplay(tabs, indented: true));
                }
                case "new":
                {
                    var url = invocation.Arguments.GetString("url")?.Trim();
                    var tab = await host.CreateTabAsync(
                        string.IsNullOrWhiteSpace(url) ? null : url,
                        ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"Opened Browser tab {tab.TabId}",
                        JsonElementFormatter.SerializeForDisplay(tab, indented: true));
                }
                case "select":
                {
                    var tabId = BrowserToolHelper.ReadTabId(invocation);
                    if (string.IsNullOrWhiteSpace(tabId))
                    {
                        return ToolResult.Failure("Missing tabId", "tabId is required for action=select.");
                    }

                    var tab = await host.SelectTabAsync(tabId, ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"Selected Browser tab {tab.TabId}",
                        JsonElementFormatter.SerializeForDisplay(tab, indented: true));
                }
                default:
                    return ToolResult.Failure("Invalid action", "action must be one of: list, new, select.");
            }
        }, cancellationToken);
}
