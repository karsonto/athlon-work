using System.Text;

namespace Athlon.Agent.Core.Prompt;

public sealed class ProductGuidanceSection : IEnvironmentPromptSection
{
    public string Name => "product:guidance";

    public int Order => PromptSectionBands.Product;

    public void Append(StringBuilder builder, EnvironmentPromptContext context)
    {
        builder.AppendLine("When context grows large, history is auto-compressed. The summary is an outline. Recover original messages with session action=list/read/search. Recover truncated tool output with session action=read_evicted. Keep the task skeleton for compaction with session action=append_note and read it with action=read_note. Call session action=compact only after that note is written, when the current phase can close. Durable facts such as preferences, people, and stable decisions are extracted into memory automatically; recall them with memory action=search.");
    }
}
