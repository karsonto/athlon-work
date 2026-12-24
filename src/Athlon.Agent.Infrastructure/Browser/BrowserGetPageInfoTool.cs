using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserGetPageInfoTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_get_page_info",
        "Get a Browser tab URL, document title, and tabId.",
        ToolSchema.Object()
            .String("tabId", BrowserToolHelper.TabIdDescription)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            using (BrowserToolHelper.UseTab(host, invocation))
            {
                var info = await host.GetPageInfoAsync(ct).ConfigureAwait(false);
                return ToolResult.Success(
                    string.IsNullOrWhiteSpace(info.Title) ? info.Url : $"{info.Title} — {info.Url}",
                    $"tabId={info.TabId}\nurl={info.Url}\ntitle={info.Title}");
            }
        }, cancellationToken);
}
