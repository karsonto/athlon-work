using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserNetworkListTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_network_list",
        "List recent network requests captured from the Browser tab (newest last). "
            + "Use browser_network_get with a requestId for full headers and bodies. "
            + "Results cover the current document after the latest navigation or refresh.",
        ToolSchema.Object()
            .Integer("limit", "Max entries to return (1-200, default 200).")
            .String("urlContains", "Optional URL substring filter.")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var limit = invocation.Arguments.TryGetInt32("limit", out var parsed)
                    ? Math.Clamp(parsed, 1, 200)
                    : 200;
                var urlContains = invocation.Arguments.GetString("urlContains");
                var result = await host.ListNetworkEntriesAsync(limit, urlContains, ct).ConfigureAwait(false);
                var content = JsonElementFormatter.SerializeForDisplay(result, indented: true);
                return ToolResult.Success(
                    $"{result.Entries.Count} network request(s) (buffered {result.TotalBuffered})",
                    content);
            }
        }, cancellationToken);
}

public sealed class BrowserNetworkGetTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_network_get",
        "Get full details for one captured network request: headers, request body, and response body.",
        ToolSchema.Object()
            .String("requestId", "Request id from browser_network_list.", required: true, minLength: 1)
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            var requestId = invocation.Arguments.GetString("requestId")?.Trim();
            if (string.IsNullOrWhiteSpace(requestId))
            {
                return ToolResult.Failure("Missing requestId", "requestId is required.");
            }

            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var detail = await host.GetNetworkEntryAsync(requestId, ct).ConfigureAwait(false);
                var content = JsonElementFormatter.SerializeForDisplay(detail, indented: true);
                return ToolResult.Success(
                    $"{detail.Summary.Method} {detail.Summary.Url}",
                    content);
            }
        }, cancellationToken);
}

public sealed class BrowserConsoleReadTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_console_read",
        "Read recent console logs and uncaught JavaScript exceptions from the Browser tab.",
        ToolSchema.Object()
            .Integer("limit", "Max entries to return (1-200, default 200).")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var limit = invocation.Arguments.TryGetInt32("limit", out var parsed)
                    ? Math.Clamp(parsed, 1, 200)
                    : 200;
                var result = await host.ReadConsoleAsync(limit, ct).ConfigureAwait(false);
                var content = JsonElementFormatter.SerializeForDisplay(result, indented: true);
                return ToolResult.Success(
                    $"{result.Entries.Count} console entry(ies) (buffered {result.TotalBuffered})",
                    content);
            }
        }, cancellationToken);
}

public sealed class BrowserDevToolsTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool, IParallelizableAgentTool
{
    private readonly BrowserNetworkListTool _networkList = new(host);
    private readonly BrowserNetworkGetTool _networkGet = new(host);
    private readonly BrowserConsoleReadTool _consoleRead = new(host);
    private readonly BrowserGetCookiesTool _cookies = new(host);

    public ToolDefinition Definition { get; } = new(
        "browser_devtools",
        "Read-only DevTools diagnostics for a Browser tab. "
        + "action=network_list: list current-document network requests (optional limit 1-200, urlContains); "
        + "action=network_get: get full headers and bodies for one request (requires requestId); "
        + "action=console_read: read current-document console logs and uncaught exceptions (optional limit 1-200); "
        + "action=cookies: read cookies for the current page or optional url.",
        ToolSchema.Object()
            .String("action", "DevTools query action.", required: true, enumValues: ["network_list", "network_get", "console_read", "cookies"])
            .Integer("limit", "Max entries to return (1-200).", minimum: 1, maximum: 200)
            .String("urlContains", "Optional URL substring filter for action=network_list.")
            .String("requestId", "Request id from action=network_list (required for action=network_get).", minLength: 1)
            .String("url", "Optional URL filter for action=cookies.")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "network_list" => _networkList.InvokeAsync(invocation, cancellationToken),
            "network_get" => _networkGet.InvokeAsync(invocation, cancellationToken),
            "console_read" => _consoleRead.InvokeAsync(invocation, cancellationToken),
            "cookies" => _cookies.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: network_list, network_get, console_read, cookies."))
        };
    }
}
