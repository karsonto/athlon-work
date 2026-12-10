using System.Text;

namespace Athlon.Agent.Core.Prompt;

/// <summary>Guidance for the parent agent on when and how to delegate via sessions_* tools.</summary>
public sealed class SubAgentDelegationSection(AppSettings settings) : IEnvironmentPromptSection
{
    public string Name => "tool:subagent-delegation";

    public int Order => PromptSectionBands.ToolGuidanceStart + 100;

    public PromptOccupancyKind OccupancyKind => PromptOccupancyKind.Subagent;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        if (!settings.SubAgent.Enabled
            || PromptModeHelper.IsChatOnly(context)
            || PromptModeHelper.IsAskMode(context)
            || PromptModeHelper.IsPlanMode(context)
            || PromptModeHelper.IsDebugMode(context))
        {
            return;
        }

        builder.AppendLine("## Delegating sub-tasks");
        builder.AppendLine("Use `subagent_run` and `subagent_inspect` when they are advertised for structured sub-agent orchestration.");
        builder.AppendLine("- **New child:** call `subagent_run` with `action=\"spawn\"`, `role` (who the child is, boundaries, output style), optional `message`, optional `label` for reuse.");
        builder.AppendLine("- **Continue:** call `subagent_run` with `action=\"send\"`, `session_key` or `label`, and a new `message`.");
        builder.AppendLine("- **Discover:** call `subagent_inspect` with `action=\"list\"` to find `session_key`, or `action=\"history\"` for transcript snippets.");
        builder.AppendLine("- **Long tasks:** `timeout_seconds=0` returns `task_id`; next turn call `subagent_inspect` with `action=\"pending_completions\"` or `action=\"task_output\"` (with `task_id`) to poll.");

        builder.AppendLine("- You may name a skill in `message` or let the child use `load_skill_through_path` from the skills list.");
        builder.AppendLine("- Wait for tool results; summarize for the user. Children cannot spawn nested agents.");
        builder.AppendLine();
    }
}
