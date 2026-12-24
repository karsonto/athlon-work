using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserReadAriaTreeTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_read_aria_tree",
        "Read the page (or a subtree rooted at ref) as an ARIA semantic tree with refs for later interaction. Prefer filter=interactive for action targeting.",
        ToolSchema.Object()
            .Integer("depth", "Optional max tree depth.")
            .String("ref", "Optional root aria ref (e.g. aria_1).")
            .String("filter", "Optional: interactive to keep only actionable controls (recommended for clicking/typing).")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(invocation, "depth", "ref", "filter");
                var json = await host.ExecuteAriaAsync("readAriaTree", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA tree");
            }
        }, cancellationToken);
}

public sealed class BrowserFindAriaNodesTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_find_aria_nodes",
        "Find ARIA nodes. Requires at least one of: name, role, or text. Prefer this over reading the full tree when locating a control.",
        ToolSchema.Object()
            .String("name", "Accessible name substring or exact match. Provide name and/or role and/or text.")
            .String("role", "ARIA/role name, e.g. button, textbox, link, or field (alias for inputs). Provide name and/or role and/or text.")
            .String("text", "Visible text substring. Provide name and/or role and/or text.")
            .String("scopeRef", "Optional aria ref to search under.")
            .Integer("limit", "Max candidates (1-10). Invalid alone — also pass name, role, or text.")
            .Boolean("interactiveOnly", "Only interactive roles.")
            .String("intent", "Optional hint: click | type | select.")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            if (!BrowserToolHelper.HasAnyStringArg(invocation, "name", "role", "text"))
            {
                return ToolResult.Failure(
                    "Invalid ARIA arguments",
                    "browser_find_aria_nodes requires at least one of: name, role, text. Example: {\"role\":\"button\",\"limit\":10}");
            }

            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(
                    invocation, "name", "role", "text", "scopeRef", "limit", "interactiveOnly", "intent");
                var json = await host.ExecuteAriaAsync("findAriaNodes", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA node candidates");
            }
        }, cancellationToken);
}

public sealed class BrowserResolveAriaRefTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_resolve_aria_ref",
        "Validate an aria ref and return a short node summary.",
        ToolSchema.Object()
            .String("ref", "Full aria ref such as aria_1.", required: true, minLength: 1)
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(invocation, "ref");
                var json = await host.ExecuteAriaAsync("resolveAriaRef", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA ref resolved");
            }
        }, cancellationToken);
}

public sealed class BrowserAriaInspectTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_aria_inspect",
        "Inspect an aria ref: role, name, states, value, nearby text, and available actions.",
        ToolSchema.Object()
            .String("ref", "Full aria ref such as aria_1.", required: true, minLength: 1)
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(invocation, "ref");
                var json = await host.ExecuteAriaAsync("ariaInspect", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA node inspected");
            }
        }, cancellationToken);
}

public sealed class BrowserAriaInteractTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_aria_interact",
        "Perform one low-risk action on an aria ref: click, type, press, or selectOption. Verify with inspect/wait afterward.",
        ToolSchema.Object()
            .String("ref", "Full aria ref such as aria_1.", required: true, minLength: 1)
            .String("action", "click | type | press | selectOption", required: true, minLength: 1)
            .String("text", "Text for type action.")
            .String("key", "Key for press action.")
            .String("value", "Option value for selectOption.")
            .String("label", "Option label for selectOption.")
            .String("mode", "type mode: replace (default) or append.")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build(),
        RequiresApproval: true);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(
                    invocation, "ref", "action", "text", "key", "value", "label", "mode");
                var json = await host.ExecuteAriaAsync("ariaInteract", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA interact completed");
            }
        }, cancellationToken);
}

public sealed class BrowserWaitForAriaTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_wait_for_aria",
        "Wait for an aria condition: appear, disappear, stable, valueChanged, expandedChanged, or selectedChanged.",
        ToolSchema.Object()
            .String("ref", "Optional aria ref.")
            .String("name", "Optional accessible name.")
            .String("role", "Optional role.")
            .String("state", "appear | disappear | stable | valueChanged | expandedChanged | selectedChanged")
            .Integer("timeoutMs", "Timeout in ms (200-30000).")
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var args = BrowserToolHelper.BuildArgsJson(
                    invocation, "ref", "name", "role", "state", "timeoutMs");
                var json = await host.ExecuteAriaAsync("waitForAria", args, ct).ConfigureAwait(false);
                return BrowserToolHelper.FromAriaJson(json, "ARIA wait completed");
            }
        }, cancellationToken);
}

public sealed class BrowserAriaQueryTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool, IParallelizableAgentTool
{
    private readonly BrowserReadAriaTreeTool _tree = new(host);
    private readonly BrowserFindAriaNodesTool _find = new(host);
    private readonly BrowserResolveAriaRefTool _resolve = new(host);
    private readonly BrowserAriaInspectTool _inspect = new(host);

    public ToolDefinition Definition { get; } = new(
        "browser_aria_query",
        "Read-only ARIA queries on a Browser tab. "
        + "action=tree: read the ARIA semantic tree (optional depth, ref, filter=interactive); "
        + "action=find: locate ARIA nodes (requires at least one of name, role, text; optional scopeRef, limit, interactiveOnly, intent); "
        + "action=resolve: validate an aria ref and return a short summary (requires ref); "
        + "action=inspect: inspect full role, name, states, value, nearby text, and actions of an aria ref (requires ref).",
        ToolSchema.Object()
            .String("action", "ARIA query action.", required: true, enumValues: ["tree", "find", "resolve", "inspect"])
            .String("ref", "ARIA ref (e.g. aria_1). Required for resolve/inspect; optional root for tree.", minLength: 1)
            .Integer("depth", "Optional max tree depth for action=tree.", minimum: 1)
            .String("filter", "Optional filter for action=tree.", enumValues: ["interactive", "all"])
            .String("name", "Accessible name substring or exact match for action=find.")
            .String("role", "ARIA role name (e.g. button, textbox, link, field) for action=find.")
            .String("text", "Visible text substring for action=find.")
            .String("scopeRef", "Optional aria ref to search under for action=find.")
            .Integer("limit", "Max candidates (1-10) for action=find.", minimum: 1, maximum: 10)
            .Boolean("interactiveOnly", "Only interactive roles for action=find.")
            .String("intent", "Optional action intent hint for action=find.", enumValues: ["click", "type", "select"])
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "tree" => _tree.InvokeAsync(invocation, cancellationToken),
            "find" => _find.InvokeAsync(invocation, cancellationToken),
            "resolve" => _resolve.InvokeAsync(invocation, cancellationToken),
            "inspect" => _inspect.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: tree, find, resolve, inspect."))
        };
    }
}
