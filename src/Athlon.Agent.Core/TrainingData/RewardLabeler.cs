using Athlon.Agent.Core.Events;

namespace Athlon.Agent.Core.TrainingData;

/// <summary>
/// Pure verifiable reward labels for a turn. Does not mutate runtime policy.
/// </summary>
public static class RewardLabeler
{
    public static Dictionary<string, double> Label(
        IReadOnlyList<ChatMessage> turnMessages,
        TurnOutcomeKind outcome,
        double heuristicScore = 0.5)
    {
        var toolResults = turnMessages
            .Where(m => m.Role == MessageRole.Tool)
            .Select(m => m.Content ?? string.Empty)
            .ToList();
        var toolCount = toolResults.Count;
        var failCount = toolResults.Count(CorrectionDetector.IsFailedToolResult);
        var successCount = toolCount - failCount;
        var firstIsSuccess = toolResults.Count > 0 && !CorrectionDetector.IsFailedToolResult(toolResults[0]);
        var hadError = failCount > 0;
        var recovered = hadError && successCount > 0;
        // Latest-turn slices usually have a single user message; treat unresolved tool
        // failures as needing a follow-up user correction (vs agent self-recovery).
        var userCorrection = hadError && !recovered;

        var outcomeScore = outcome switch
        {
            TurnOutcomeKind.Completed => 1.0,
            TurnOutcomeKind.MaxToolRoundsReached => 0.2,
            TurnOutcomeKind.Cancelled => 0.0,
            TurnOutcomeKind.Failed => 0.0,
            _ => 0.5
        };

        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["tool_success_rate"] = toolCount == 0 ? 0.0 : (double)successCount / toolCount,
            ["first_tool_success"] = firstIsSuccess ? 1.0 : 0.0,
            ["error_then_recover"] = recovered ? 1.0 : 0.0,
            ["user_correction_needed"] = userCorrection ? 1.0 : 0.0,
            ["turn_outcome"] = outcomeScore,
            ["heuristic_score"] = Math.Clamp(heuristicScore, 0.0, 1.0),
            ["has_tools"] = toolCount > 0 ? 1.0 : 0.0
        };
    }

    public static string ClassifyError(string? toolResultContent)
    {
        if (string.IsNullOrWhiteSpace(toolResultContent) || !CorrectionDetector.IsFailedToolResult(toolResultContent))
            return "none";

        var text = toolResultContent;
        if (ContainsAny(text, "not found", "ENOENT", "不存在", "path not found", "No such file"))
            return "not_found";
        if (ContainsAny(text, "permission", "denied", "Unauthorized", "EACCES", "禁止"))
            return "permission";
        if (ContainsAny(text, "timeout", "超时", "timed out"))
            return "timeout";
        if (ContainsAny(text, "parse", "JSON", "invalid argument", "Invalid", "格式"))
            return "parse";
        return "other";
    }

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}
