using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Streaming;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Classifies tools that fold into the single per-turn activity summary ("N tools used").
///
/// <c>cua</c> / <c>cua_*</c> fold like other tools so Computer Use does not spam one full tool card
/// per step. Screenshots still land in the Computer Use monitor. <c>browser_screenshot</c> keeps a
/// full card because its image is the primary result in the transcript.
/// </summary>
internal static class TurnActivityClassifier
{
    private static readonly HashSet<string> KeepAsToolCard = new(StringComparer.Ordinal)
    {
        "browser_screenshot"
    };

    public static bool IsActivityTool(string? toolName) =>
        !string.IsNullOrWhiteSpace(toolName) && !KeepAsToolCard.Contains(toolName);

    public static bool IsActivityToolStreamEvent(AgentStreamEvent streamEvent, Func<string, string?>? resolveToolName = null) =>
        streamEvent switch
        {
            AgentStreamEvent.ToolCallStart(_, var toolName, _) => IsActivityTool(toolName),
            AgentStreamEvent.ToolCallArgs(var toolCallId, _) =>
                IsActivityTool(resolveToolName?.Invoke(toolCallId)),
            AgentStreamEvent.ToolCallEnd(var toolCallId) =>
                IsActivityTool(resolveToolName?.Invoke(toolCallId)),
            AgentStreamEvent.ToolCallResult(var toolCallId, var content, _, _) =>
                IsActivityTool(resolveToolName?.Invoke(toolCallId) ?? TryParseToolName(content)),
            AgentStreamEvent.ToolCallOutput(var toolCallId, _) =>
                IsActivityTool(resolveToolName?.Invoke(toolCallId)),
            _ => false
        };

    private static string? TryParseToolName(string content)
    {
        ToolMessageDisplayParser.ParseToolContent(
            content,
            out _,
            out var toolName,
            out _,
            out _,
            out _,
            out _,
            out _);
        return toolName;
    }
}
