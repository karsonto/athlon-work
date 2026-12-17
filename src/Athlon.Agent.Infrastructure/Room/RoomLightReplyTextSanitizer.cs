using System.Text.RegularExpressions;

namespace Athlon.Agent.Infrastructure.Room;

/// <summary>
/// Strips leaked / invented function-calling markup from chat-only room turns
/// so the bubble never shows raw tool_call XML/JSON when tools were disabled.
/// </summary>
public static partial class RoomLightReplyTextSanitizer
{
    [GeneratedRegex(
        @"<tool_call\b[\s\S]*?</tool_call\s*>|" +
        @"<function_call\b[\s\S]*?</function_call\s*>|" +
        @"<tool_request\b[\s\S]*?</tool_request\s*>|" +
        @"<function\b[^>]*>[\s\S]*?</function\s*>|" +
        @"<\|tool_call_begin\|>[\s\S]*?<\|tool_call_end\|>|" +
        @"<\|tool_calls_section_begin\|>[\s\S]*?<\|tool_calls_section_end\|>|" +
        @"```(?:json|tool|tool_call|xml)?\s*[\r\n]+\{[\s\S]*?""(?:name|tool_name|function)""\s*:[\s\S]*?```",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ToolCallMarkupRegex();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex ExcessNewlinesRegex();

    public static string StripLeakedToolCalls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text ?? string.Empty;
        }

        var cleaned = ToolCallMarkupRegex().Replace(text, string.Empty);
        cleaned = ExcessNewlinesRegex().Replace(cleaned, "\n\n").Trim();
        return cleaned;
    }
}
