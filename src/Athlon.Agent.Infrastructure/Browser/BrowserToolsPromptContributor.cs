using System.Text;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserToolsPromptContributor(IBrowserWorkspaceState browserWorkspaceState) : IRuntimeContextContributor
{
    public int Priority => 45;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        if (!PromptModeHelper.HasBrowserTools(context))
        {
            return;
        }

        if (browserWorkspaceState.HasOpenBrowserTab)
        {
            // Aligned with edge-plugin browser-agent rules: read → find → inspect → act → verify.
            builder.AppendLine("Browser workspace tools are available for the open Browser tabs.");
            builder.AppendLine(
                "Call browser_tabs(action=\"list\") to see every Browser tabId. Pass that tabId to page tools to operate a specific tab. Omit tabId to use the active Browser tab. Use browser_tabs(action=\"new\") to open another tab, or browser_navigate(..., newTab=true).");
            builder.AppendLine("Rules:");
            builder.AppendLine("1. Prefer find then act: browser_aria_query(action=\"find\") → browser_aria_query(action=\"inspect\") → browser_aria_interact → browser_wait_for_aria.");
            builder.AppendLine("2. browser_aria_query(action=\"find\") requires at least one of name, role, or text (limit alone is invalid).");
            builder.AppendLine("3. For form fields, prefer role=\"field\" or role=\"textbox\" with name/text; for buttons use text+role=\"button\".");
            builder.AppendLine("4. Use browser_aria_query(action=\"tree\", filter=\"interactive\") when you need page structure; avoid repeatedly reading the full tree.");
            builder.AppendLine("5. Use full refs exactly as returned (e.g. aria_1). Do not invent CSS selectors first.");
            builder.AppendLine("6. One action tool at a time; verify after each action before the next step.");
            builder.AppendLine("7. For API or page errors: browser_devtools(action=\"network_list\") → browser_devtools(action=\"network_get\", requestId=...) (one requestId at a time); use browser_devtools(action=\"console_read\") for JS errors.");
            builder.AppendLine("8. UI interaction uses browser_aria_query / browser_aria_interact; network, console, and cookie analysis uses browser_devtools.");
            builder.AppendLine("9. browser_devtools(action=\"cookies\") reads stored cookies for the current site; omit url to use the open page, or pass an http(s) URL.");
            builder.AppendLine("10. After browser_navigate or browser_aria_interact, call browser_screenshot to see the current page before deciding the next step (capture waits for load/paint). Pass full_page=true when you need the whole document rather than the visible area.");
            builder.AppendLine("11. In the final report, decide whether a screenshot is needed. Include one only when it helps the reader verify the outcome. When you do, cite it as Markdown ![说明](screenshot:文件名) using the exact screenshot_file name from browser_screenshot (for example ![登录页](screenshot:browser-frame-0a1b.png)). Never cite screenshot_path, a file:// URL, or a local path, and do not paste base64. If no screenshot is needed, do not add a citation.");
            builder.AppendLine("12. The user can refresh, edit, or navigate the Browser tab at any time. Before describing the current page, read it again with browser_get_page_info, browser_aria_query, or browser_screenshot. Do not reuse ARIA trees, screenshots, network lists, or console logs from earlier turns after the page may have changed. browser_devtools network and console results cover the current document only.");
            builder.AppendLine("13. To write automation from a user walkthrough, ask the user to record in the Browser toolbar, then call browser_recording(action=\"list\") → browser_recording(action=\"read\", recordingId=...) → browser_recording(action=\"network_get\", recordingId=..., requestId=...) for API details. Prefer recorded selectors, roles, and request shapes over guessing. Recorded steps include iframe actions and iframe network requests; use frameUrl to see which frame a step came from.");
            return;
        }

        builder.AppendLine(
            "No Browser tab is open yet. Call browser_tabs(action=\"new\") or browser_navigate with an https:// or file:/// URL (or a local absolute path); after it succeeds, ARIA page tools unlock on the next model step in the same turn.");
        builder.AppendLine(
            "Existing Browser recordings can still be read with browser_recording(action=\"list\"|\"read\"|\"network_get\").");
    }
}
