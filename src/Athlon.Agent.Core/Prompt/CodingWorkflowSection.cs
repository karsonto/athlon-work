using System.Text;

namespace Athlon.Agent.Core.Prompt;

public sealed class CodingWorkflowSection : IEnvironmentPromptSection
{
    public string Name => "workflow:coding";

    public int Order => PromptSectionBands.WorkflowStart + 10;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        if (PromptModeHelper.IsToolUseDisabled(context)
            || PromptModeHelper.IsAskMode(context)
            || PromptModeHelper.IsPlanMode(context)
            || PromptModeHelper.IsDebugMode(context))
        {
            return;
        }

        builder.AppendLine("Coding workflow:");
        builder.AppendLine("- Requirements: First read and understand the user's request thoroughly. If anything is ambiguous, missing, or unclear, ask the user for clarification before proceeding.");

        builder.AppendLine("- Planning: for multi-step or multi-file tasks, explore first; follow Long-task discipline when todo_write is advertised.");
        builder.AppendLine("- Verification: when file_write, file_edit, or apply_patch and execute_command are advertised, after a write run execute_command with project-appropriate checks.");
        builder.AppendLine("- Run only tests related to your changes, not the full suite. Treat command output as ground truth; fix root causes and re-run until checks pass before claiming completion.");

        builder.AppendLine("- Standards: read before editing; make minimal focused changes; fix root causes; match existing style; do not fix unrelated issues.");
        builder.AppendLine("- Persistence: keep working until the current task is verified, not merely edited.");
        builder.AppendLine();
    }
}
