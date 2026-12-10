using Athlon.Agent.Core;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Infrastructure.Prompt;

/// <summary>
/// Guides the model to use session-scoped memory and the account-level habit profile
/// whenever <c>memory</c> is advertised (and profile is enabled for action=profile).
/// </summary>
public sealed class MemoryPolicySection(AppSettings settings) : IEnvironmentPromptSection
{
    public string Name => "workflow:memory";

    public int Order => PromptSectionBands.WorkflowStart + 6;

    public PromptSectionPlacement Placement => PromptSectionPlacement.PreCall;

    public void Append(System.Text.StringBuilder builder, EnvironmentPromptContext context)
    {
        var memoryAdvertised = context.Tools.Any(
            tool => string.Equals(tool.Name, "memory", StringComparison.OrdinalIgnoreCase));
        if (!memoryAdvertised)
        {
            return;
        }

        if (PromptModeHelper.HasAdvertisedTools(context)
            && !PromptModeHelper.IsChatOnly(context)
            && !string.IsNullOrWhiteSpace(context.WorkspaceRoot))
        {
            builder.AppendLine("Project session memory:");
            builder.AppendLine("- Long-term memory is scoped to the current workspace and this conversation session. It stores durable facts. The live task skeleton is session action=read_note, not memory.");
            builder.AppendLine("- When memory is advertised, action=search reads curated memory only. Archived conversation transcripts are not memory files; use session action=list/read/search for those. There is no memory write tool; do not use memory in place of session action=append_note.");
            builder.AppendLine("- Call memory action=search before answering questions about preferences, people, stable decisions, or deadlines. Do not use it for the current goal or next step.");
            builder.AppendLine("- Use memory action=get to read full context around matched lines (path relative to the session memory directory, e.g. MEMORY.md or 2026-04-01.md).");
            builder.AppendLine();
        }

        if (settings.Profile.Enabled)
        {
            builder.AppendLine("Account profile:");
            builder.AppendLine("- memory action=profile reads the account-level profile, shared across every workspace and session: user habits (how they want to be addressed, language, tone, response format) and lessons distilled from past corrections. It may come from a remote store and can lag slightly.");
            builder.AppendLine("- Call memory action=profile at the start of a conversation, whenever tone or output format matters, or before reusing an approach that previously went wrong. Read before assuming a preference.");
            builder.AppendLine("- The profile is maintained automatically after each turn; there is no write tool. When the user states a lasting preference, just acknowledge it normally.");
            builder.AppendLine("- action=profile is not session memory: action=search/get only cover project facts for the current session. Do not mix the two.");
            builder.AppendLine();
        }
    }
}
