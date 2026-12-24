using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserNavigateTool(IBrowserAutomationHost host) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_navigate",
        "Navigate a Browser workspace tab. Pass url to open a page (creates a Browser tab if none exists). "
            + "Special url values: \"back\", \"forward\", \"reload\". "
            + "Pass tabId to navigate a specific tab, or newTab=true to open a fresh tab first.",
        ToolSchema.Object()
            .String(
                "url",
                "Absolute URL (https://… or file:///…), host name, or back/forward/reload.",
                required: true,
                minLength: 1)
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Boolean("newTab", "When true, create a new Browser tab before navigating.", defaultValue: false)
            .Build(),
        RequiresApproval: true);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            var url = invocation.Arguments.GetString("url")?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url))
            {
                return ToolResult.Failure("Missing url", "url is required.");
            }

            BrowserNavigateAction action;
            string? navigateUrl = null;
            if (string.Equals(url, "back", StringComparison.OrdinalIgnoreCase))
            {
                action = BrowserNavigateAction.Back;
            }
            else if (string.Equals(url, "forward", StringComparison.OrdinalIgnoreCase))
            {
                action = BrowserNavigateAction.Forward;
            }
            else if (string.Equals(url, "reload", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(url, "refresh", StringComparison.OrdinalIgnoreCase))
            {
                action = BrowserNavigateAction.Reload;
            }
            else
            {
                action = BrowserNavigateAction.Url;
                navigateUrl = url;
            }

            var newTab = invocation.Arguments.GetBoolean("newTab");
            string? tabId = BrowserToolHelper.ReadTabId(invocation);
            if (newTab)
            {
                var created = await host.CreateTabAsync(
                    action == BrowserNavigateAction.Url ? navigateUrl : null,
                    ct).ConfigureAwait(false);
                tabId = created.TabId;
                if (action != BrowserNavigateAction.Url)
                {
                    using (host.UseTab(tabId))
                    {
                        await host.NavigateAsync(action, navigateUrl, ct).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                using (host.UseTab(tabId))
                {
                    await host.NavigateAsync(action, navigateUrl, ct).ConfigureAwait(false);
                }
            }

            BrowserPageInfo info;
            using (host.UseTab(tabId))
            {
                info = await host.GetPageInfoAsync(ct).ConfigureAwait(false);
            }

            var summary = action == BrowserNavigateAction.Url
                ? $"Navigated to {info.Url}"
                : $"Browser {action.ToString().ToLowerInvariant()}";
            var content =
                $"tabId={info.TabId}\nurl={info.Url}\ntitle={info.Title}\n" +
                "ARIA page tools (browser_aria_query, browser_aria_interact, …) are now available for the next model step.";
            return ToolResult.Success(summary, content);
        }, cancellationToken);
}
