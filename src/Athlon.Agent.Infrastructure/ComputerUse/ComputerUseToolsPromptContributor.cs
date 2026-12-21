using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Infrastructure.ComputerUse;

public sealed class ComputerUseToolsPromptContributor(
    IAgentRunContextAccessor runContextAccessor) : IComputerUseRuntimeContextContributor
{
    public int Priority => 1;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        if (runContextAccessor.Current?.ComputerUseActive != true)
        {
            return;
        }

        builder.AppendLine("Computer Use mode is active. Only cua, cua_get_api_reference and cua_reset are available.");
        builder.AppendLine("Call cua_reset to discard this session's app/window/snapshot handles and release any held mouse button or key. It keeps application approvals, so an approved app does not need approving again.");
        builder.AppendLine("Approvals are per application (executable path when known, otherwise process name), not per session.");
        builder.AppendLine("Object flow:");
        builder.AppendLine("1. getApp({ selector }) selects the application (window title or process name) and returns appHandle + windowId.");
        builder.AppendLine("2. getState({ app }) returns a snapshotId plus the accessibility tree; element ids belong to that snapshot.");
        builder.AppendLine("3. Act on those element ids with invoke, setValue, performAction, selectText, or pointer actions.");
        builder.AppendLine("4. Re-read getState after an action. Never reuse element ids from an older snapshot.");
        builder.AppendLine("Coordinate rules (apply to every observation result):");
        builder.AppendLine("- x/y are screenshot pixels from the observation's image.width/image.height; use the center of a node's image_bounds when the target is visible.");
        builder.AppendLine("- Never pass UI tree `bounds` (physical desktop pixels) as x/y, and never multiply by dpi_scale. The host maps screenshot pixels to the desktop.");
        builder.AppendLine("- Prefer elementId over pixels: the host acts through the control without moving the pointer. Use pixels for canvas-drawn or custom targets.");
        builder.AppendLine("Disturbance levels (always start at 4; escalate only after a refusal):");
        builder.AppendLine("- 4 window_targeted: invoke/setValue/element clicks/posted window input. Never takes focus. DEFAULT.");
        builder.AppendLine("- 3 show: raise a minimized window without focusing it.");
        builder.AppendLine("- 2 activate: takes the foreground — do NOT call by default.");
        builder.AppendLine("- 1 system_input: real mouse/keyboard; only when settings allow and useSystemInput:true is set.");
        builder.AppendLine("Prefer invoke over click, setValue over typeText, show over activate. After a failure, re-observe (getState) before retrying; use remaining_levels / level / background_input from the result.");
        builder.AppendLine("Rules:");
        builder.AppendLine("1. Verify every action from the returned screenshot before continuing; call getState when you need a new tree.");
        builder.AppendLine("2. On stale_frame, off_monitor, or a missing element, call getState again instead of retrying the same coordinates.");
        builder.AppendLine("3. Combine several operations in one reply only when they are independent; otherwise observe between actions.");
        builder.AppendLine("4. Do not claim completion until the visible desktop state confirms the requested result.");
    }
}
