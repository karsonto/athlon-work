using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Infrastructure.ComputerUse;

public sealed class ComputerUseToolsPromptContributor(
    IAgentRunContextAccessor runContextAccessor,
    AppSettings settings) : IComputerUseRuntimeContextContributor
{
    public int Priority => 1;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        if (runContextAccessor.Current?.ComputerUseActive != true)
        {
            return;
        }

        var systemInputAllowed = !settings.ComputerUse.BlockSystemInput;
        builder.AppendLine("Computer Use mode is active. Only cua, cua_get_api_reference and cua_reset are available.");
        builder.AppendLine("Goal: operate the user's whole desktop — any visible app, game, or CEF shell — until the requested outcome is on screen.");
        builder.AppendLine("Call cua_reset to discard this session's app/window/snapshot handles and release any held mouse button or key. It keeps application approvals, so an approved app does not need approving again.");
        builder.AppendLine("Approvals are per application (executable path when known, otherwise process name), not per session.");
        builder.AppendLine("Object flow:");
        builder.AppendLine("1. To open an app that is not running, call launchApp({ name: \"edge\" }) — never click the taskbar. launchApp captures the window into the monitor and restores the previous foreground so browsers stay in the background.");
        builder.AppendLine("2. getApp({ selector }) selects a visible application and returns appHandle + windowId.");
        builder.AppendLine("3. getState({ app }) returns a snapshotId plus the accessibility tree; element ids belong to that snapshot.");
        builder.AppendLine("4. Act on those element ids with invoke, setValue, performAction, selectText, or pointer actions.");
        builder.AppendLine("5. After step_status=settled, element ids from the previous snapshot are stale. After step_status=unchanged, they still name the same controls.");
        builder.AppendLine("Never select Athlon itself (\"Computer Use\" monitor, or the shell titled 灵枢 / Athlon.Agent.App) — that is the agent UI, not a target app. Pick the real application from listWindows (Steam, Edge, games, …).");
        builder.AppendLine("If listWindows already shows the app, call getApp with that title (or its appHandle id). Do not guess Program Files paths; launchApp(\"steam\") resolves the install when needed, and an already-running app is reused.");
        builder.AppendLine("Coordinate rules (apply to every observation result):");
        builder.AppendLine("- x/y are screenshot pixels from the observation's image.width/image.height; use the center of a node's image_bounds when the target is visible.");
        builder.AppendLine("- Never pass UI tree `bounds` (physical desktop pixels) as x/y, and never multiply by dpi_scale. The host maps screenshot pixels to the desktop.");
        builder.AppendLine("- Prefer elementId over pixels: the host acts through the control without moving the pointer. Use pixels for canvas-drawn or custom targets (Steam, games, CEF).");
        builder.AppendLine("Disturbance levels (always start at 4; escalate only after a refusal or no visual change):");
        builder.AppendLine("- 4 window_targeted: invoke/setValue/element clicks/posted window input. Never takes focus. DEFAULT first try.");
        builder.AppendLine("- 3 show: raise a minimized window without focusing it.");
        builder.AppendLine("- 2 activate: takes the foreground when the target must be frontmost.");
        if (systemInputAllowed)
        {
            builder.AppendLine("- 1 system_input: real mouse/keyboard. AVAILABLE. Pass useSystemInput:true when background/posted input leaves the frame unchanged (Steam, games, CEF). The host also auto-escalates once after a silent ignore.");
            builder.AppendLine("Full desktop control is enabled. Prefer soft channels first; when step_status=unchanged after a click on a game/CEF UI, retry with useSystemInput:true (or activate then click) instead of giving up.");
        }
        else
        {
            builder.AppendLine("- 1 system_input: real mouse/keyboard; disabled in settings — ask the user to enable \"允许系统键鼠\" in Computer Use settings for full desktop control.");
        }

        builder.AppendLine("Prefer invoke over click, setValue over typeText, show over activate. After a failure, re-observe (getState) before retrying; use remaining_levels / level / background_input from the result.");
        builder.AppendLine("Browsers (Edge, Chrome, …): prefer invoke/setValue and backgroundClick/backgroundText. Call show when minimized. Games and Steam: expect sparse/empty UI trees — use screenshot pixels and system input when posts do nothing.");
        builder.AppendLine("Rules:");
        builder.AppendLine("1. Trust step_status, step_done, screen_changed and frame_unchanged. They are decided locally; do not re-judge them.");
        builder.AppendLine("2. step_status=settled means the attached screenshot is already the new desktop. Do not call getState only to refresh the picture. Call getState when you need element ids.");
        builder.AppendLine("3. step_status=unchanged or screen_changed=false means the soft action did not move the target. Do not call getState only to stare; escalate channel (useSystemInput / activate) or pick a different control.");
        builder.AppendLine("4. step_done=true means a value write was read back. Do not re-observe to check that text.");
        builder.AppendLine("5. frame_unchanged=true means getState repeated the previous snapshot and omitted the picture on purpose.");
        builder.AppendLine("6. confirmation_required means the action looks like send, delete, purchase, or a password field. Call the same method again with confirmRisk:true so the user is asked. An application grant does not cover it. Do not set confirmRisk before that refusal.");
        builder.AppendLine("7. stale_target means the control's role, label or bounds moved. Call getState and use the new element id.");
        builder.AppendLine("8. On stale_frame, off_monitor, or a missing element, call getState again instead of retrying the same coordinates.");
        builder.AppendLine("9. Do not claim the user's task is finished until step_done is true or a settled frame shows the requested result.");
    }
}
