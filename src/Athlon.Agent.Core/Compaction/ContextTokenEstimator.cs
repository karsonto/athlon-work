using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Character-based token estimation aligned with AgentScope <c>TokenCounterUtil</c>, conservative
/// for ASCII. CJK characters are counted separately: BPE tokenizers spend most of a token on each
/// of them, so the ASCII ratio would underestimate Chinese text by half.
/// </summary>
public static class ContextTokenEstimator
{
    private const double CharsPerToken = 2.5;
    private const double CjkTokensPerChar = 0.8;
    private const int MessageOverhead = 5;
    private const int ToolCallOverhead = 10;
    private const int ToolResultOverhead = 8;
    private const int ImageAttachmentEstimate = 900;

    private static int EstimateRawTextTokens(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        if (System.Text.Ascii.IsValid(text))
        {
            return (int)Math.Ceiling(text.Length / CharsPerToken);
        }

        var cjk = 0;
        foreach (var c in text)
        {
            if (IsCjk(c))
            {
                cjk++;
            }
        }

        return (int)Math.Ceiling((text.Length - cjk) / CharsPerToken + cjk * CjkTokensPerChar);
    }

    private static bool IsCjk(char c) =>
        c is >= '\u2E80' and <= '\u9FFF'
            or >= '\uAC00' and <= '\uD7AF'
            or >= '\uF900' and <= '\uFAFF'
            or >= '\uFF00' and <= '\uFFEF';

    /// <summary>Public helper for budget overhead estimation.</summary>
    public static int EstimateTextTokens(string? text, double calibrationMultiplier = 1.0)
    {
        var tokens = EstimateRawTextTokens(text);
        return calibrationMultiplier <= 0 || Math.Abs(calibrationMultiplier - 1.0) < 0.001
            ? tokens
            : (int)Math.Ceiling(tokens * calibrationMultiplier);
    }

    public static int EstimateCharacterBudget(int tokens) =>
        tokens <= 0 ? 0 : (int)Math.Floor(tokens * CharsPerToken);

    public static int EstimateTokensForCharacters(int chars) =>
        chars <= 0 ? 0 : (int)Math.Ceiling(chars / CharsPerToken);

    public static int EstimateModelRequest(AgentModelRequest request)
    {
        var total = request.Messages.Sum(EstimateModelMessage);
        foreach (var tool in request.Tools)
        {
            total += ToolCallOverhead;
            total += EstimateRawTextTokens(tool.Name);
            total += EstimateRawTextTokens(tool.Description);
            total += EstimateRawTextTokens(tool.ParametersSchema.ToCanonicalJson());
        }
        return total;
    }

    public static int EstimateModelResponse(AgentModelResponse response)
    {
        var total = EstimateRawTextTokens(response.Content) + EstimateRawTextTokens(response.ReasoningContent);
        foreach (var call in response.ToolCalls)
        {
            total += ToolCallOverhead + EstimateRawTextTokens(call.Name) + EstimateRawTextTokens(call.Id);
            total += EstimateRawTextTokens(call.Arguments.ToJsonString());
        }
        return total;
    }

    public static int EstimateModelMessage(AgentModelMessage message)
    {
        var total = MessageOverhead
            + EstimateRawTextTokens(message.Role)
            + EstimateRawTextTokens(message.Content?.ToString())
            + EstimateRawTextTokens(message.ReasoningContent);
        if (message.ToolCalls is { Count: > 0 })
        {
            foreach (var call in message.ToolCalls)
            {
                total += ToolCallOverhead + EstimateRawTextTokens(call.Name) + EstimateRawTextTokens(call.Id);
                total += EstimateRawTextTokens(call.Arguments.ToJsonString());
            }
        }
        return total;
    }

    public static int ResolveEffectiveEstimate(
        IReadOnlyList<ChatMessage> messages,
        ContextCompactionSettings settings,
        ContextBudgetSnapshot? budget,
        int? knownRawHistoryEstimate = null)
    {
        var estimated = knownRawHistoryEstimate
            ?? Estimate(
                messages,
                settings.IncludeReasoningInModelContext,
                maxToolScreenshots: settings.MaxToolScreenshotsInModelContext,
                hygiene: settings.RequestHistoryHygiene);
        if (budget is null)
        {
            return estimated;
        }

        return Math.Max(estimated, budget.EstimatedHistory);
    }

    public static int Estimate(
        IReadOnlyList<ChatMessage> messages,
        bool includeReasoningInModelContext = false,
        double calibrationMultiplier = 1.0,
        int maxToolScreenshots = int.MaxValue,
        RequestHistoryHygieneSettings? hygiene = null)
    {
        if (messages.Count == 0)
        {
            return 0;
        }

        var pairedToolCallIds = ResolvePairedToolCallIds(messages, hygiene);
        var toolNamesByCallId = ResolveToolNamesByCallId(messages);
        var uiTreeStripIndexes = hygiene is { Enabled: true }
            ? ResolveUiTreeStripIndexes(messages, hygiene, toolNamesByCallId)
            : null;
        var remainingToolScreenshots = Math.Max(0, maxToolScreenshots);
        var total = 0;
        // Newest-first allocation for tool screenshots (matches the trailing media suffix).
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            var message = messages[index];
            if (message.Role == MessageRole.Compaction)
            {
                continue;
            }

            total += EstimateMessageCore(
                message,
                includeReasoningInModelContext,
                ref remainingToolScreenshots,
                hygiene,
                pairedToolCallIds,
                toolNamesByCallId,
                uiTreeStripIndexes?.Contains(index) == true);
        }

        return calibrationMultiplier <= 0 || Math.Abs(calibrationMultiplier - 1.0) < 0.001
            ? total
            : (int)Math.Ceiling(total * calibrationMultiplier);
    }

    public static int EstimateMessage(
        ChatMessage message,
        bool includeReasoningInModelContext = false,
        RequestHistoryHygieneSettings? hygiene = null)
    {
        var unlimited = int.MaxValue;
        return EstimateMessageCore(
            message,
            includeReasoningInModelContext,
            ref unlimited,
            hygiene,
            pairedToolCallIds: null);
    }

    public static int EstimateMessage(
        ChatMessage message,
        bool includeReasoningInModelContext,
        ref int remainingToolScreenshots) =>
        EstimateMessageCore(
            message,
            includeReasoningInModelContext,
            ref remainingToolScreenshots,
            hygiene: null,
            pairedToolCallIds: null);

    private static int EstimateMessageCore(
        ChatMessage message,
        bool includeReasoningInModelContext,
        ref int remainingToolScreenshots,
        RequestHistoryHygieneSettings? hygiene,
        HashSet<string>? pairedToolCallIds,
        Dictionary<string, string>? toolNamesByCallId = null,
        bool uiTreeStripped = false)
    {
        if (message.Role == MessageRole.Compaction)
        {
            return 0;
        }

        var content = message.Content;
        if (uiTreeStripped && !string.IsNullOrEmpty(content))
        {
            content = RequestHistoryHygiene.StripUiTree(content);
        }

        var tokens = MessageOverhead;
        tokens += EstimateRawTextTokens(message.Role.ToString());

        switch (message.Role)
        {
            case MessageRole.User:
            case MessageRole.Assistant:
            case MessageRole.System:
            case MessageRole.Summary:
                tokens += IsToolPayloadMessage(message, hygiene)
                    ? EstimateClampedToolResultTokens(content, hygiene, ResolveLimitForMessage(message, hygiene, toolNamesByCallId))
                    : EstimateRawTextTokens(content);
                if (ReasoningInModelContext.CountsTowardEstimate(message, includeReasoningInModelContext))
                {
                    tokens += EstimateRawTextTokens(message.ReasoningContent);
                }

                tokens += EstimateToolCallsTokens(message.ToolCallsJson, hygiene, pairedToolCallIds);
                break;
            case MessageRole.Tool:
                tokens += ToolResultOverhead;
                tokens += EstimateClampedToolResultTokens(content, hygiene, ResolveLimitForMessage(message, hygiene, toolNamesByCallId));
                break;
            default:
                tokens += EstimateRawTextTokens(content);
                break;
        }

        if (message.ImageAttachments is { Count: > 0 } images)
        {
            var imageCount = message.Role == MessageRole.Tool
                ? Math.Min(images.Count, Math.Max(0, remainingToolScreenshots))
                : images.Count;
            if (message.Role == MessageRole.Tool)
            {
                remainingToolScreenshots -= imageCount;
            }

            tokens += imageCount * ImageAttachmentEstimate;
        }

        return tokens;
    }

    public static int EstimateSuffix(
        IReadOnlyList<ChatMessage> messages,
        int startIndex,
        bool includeReasoningInModelContext = false,
        int maxToolScreenshots = int.MaxValue,
        RequestHistoryHygieneSettings? hygiene = null)
    {
        if (startIndex < 0 || startIndex >= messages.Count)
        {
            return 0;
        }

        var pairedToolCallIds = ResolvePairedToolCallIds(messages, hygiene);
        var remainingToolScreenshots = Math.Max(0, maxToolScreenshots);
        var total = 0;
        for (var i = messages.Count - 1; i >= startIndex; i--)
        {
            var message = messages[i];
            if (message.Role == MessageRole.Compaction)
            {
                continue;
            }

            total += EstimateMessageCore(
                message,
                includeReasoningInModelContext,
                ref remainingToolScreenshots,
                hygiene,
                pairedToolCallIds);
        }

        return total;
    }

    /// <summary>
    /// Tool-call ids that have a matching Tool message in <paramref name="messages"/>.
    /// Mirrors <see cref="RequestHistoryHygiene.ApplyToModelMessages"/>'s pairing so argument
    /// clamping never touches calls that hygiene would leave untouched.
    /// </summary>
    private static HashSet<string>? ResolvePairedToolCallIds(
        IReadOnlyList<ChatMessage> messages,
        RequestHistoryHygieneSettings? hygiene)
    {
        if (hygiene is not { Enabled: true })
        {
            return null;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            if (message.Role != MessageRole.Tool || ModelMessageBuilder.IsRunningToolResult(message.Content))
            {
                continue;
            }

            var id = ModelMessageBuilder.ExtractToolCallId(message.Content);
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id!);
            }
        }

        return ids;
    }

    /// <summary>
    /// True when hygiene treats this message as a tool payload (role Tool, or a user message
    /// carrying a formatted tool output). Clamping is a conservative upper bound on hygiene's output.
    /// </summary>
    private static bool IsToolPayloadMessage(ChatMessage message, RequestHistoryHygieneSettings? hygiene)
    {
        if (hygiene is not { Enabled: true })
        {
            return false;
        }

        if (message.Role == MessageRole.Tool)
        {
            return true;
        }

        if (message.Role != MessageRole.User || string.IsNullOrEmpty(message.Content))
        {
            return false;
        }

        return message.Content.StartsWith("[Tool output]", StringComparison.Ordinal)
            || message.Content.Contains("ToolCallId:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Maps tool-call ids to tool names by scanning assistant messages. Hygiene uses the same lookup
    /// to pick per-tool result budgets; both sides must agree or budgets drift.
    /// </summary>
    private static Dictionary<string, string>? ResolveToolNamesByCallId(IReadOnlyList<ChatMessage> messages)
    {
        Dictionary<string, string>? names = null;
        foreach (var message in messages)
        {
            var calls = AssistantToolCallsCodec.Deserialize(message.ToolCallsJson);
            if (calls is not { Count: > 0 })
            {
                continue;
            }

            foreach (var call in calls)
            {
                if (!string.IsNullOrWhiteSpace(call.Id))
                {
                    names ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    names[call.Id] = call.Name;
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Indexes of Computer Use observations whose <c>ui_tree</c> history hygiene summarizes.
    /// Mirrors <see cref="RequestHistoryHygiene"/>'s newest-first retention so the estimate matches
    /// the payload that is actually sent.
    /// </summary>
    private static HashSet<int>? ResolveUiTreeStripIndexes(
        IReadOnlyList<ChatMessage> messages,
        RequestHistoryHygieneSettings hygiene,
        Dictionary<string, string>? toolNamesByCallId)
    {
        if (!hygiene.PruneHistoricalUiTree || toolNamesByCallId is null)
        {
            return null;
        }

        var retained = 0;
        var strip = new HashSet<int>();
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            var message = messages[index];
            if (message.Role != MessageRole.Tool
                || string.IsNullOrWhiteSpace(message.Content)
                || !message.Content.Contains("\"ui_tree\"", StringComparison.Ordinal))
            {
                continue;
            }

            var callId = ModelMessageBuilder.ExtractToolCallId(message.Content);
            if (string.IsNullOrWhiteSpace(callId)
                || !toolNamesByCallId.TryGetValue(callId!, out var toolName)
                || !string.Equals(toolName, ComputerUseToolNames.Observe, StringComparison.Ordinal))
            {
                continue;
            }

            if (retained < hygiene.HistoryUiTreeRetention)
            {
                retained++;
                continue;
            }

            strip.Add(index);
        }

        return strip;
    }

    private static ToolResultLimit? ResolveLimitForMessage(
        ChatMessage message,
        RequestHistoryHygieneSettings? hygiene,
        Dictionary<string, string>? toolNamesByCallId)
    {
        if (hygiene is not { Enabled: true } || hygiene.ToolResultOverrides.Count == 0)
        {
            return null;
        }

        var callId = ModelMessageBuilder.ExtractToolCallId(message.Content);
        if (string.IsNullOrWhiteSpace(callId)
            || toolNamesByCallId is null
            || !toolNamesByCallId.TryGetValue(callId!, out var toolName))
        {
            return null;
        }

        return hygiene.ResolveToolResultLimit(toolName);
    }

    private static int EstimateClampedToolResultTokens(
        string? content,
        RequestHistoryHygieneSettings? hygiene,
        ToolResultLimit? limit = null)
    {
        var tokens = EstimateRawTextTokens(content);
        if (hygiene is not { Enabled: true } || string.IsNullOrEmpty(content))
        {
            return tokens;
        }

        var effective = limit ?? new ToolResultLimit(
            hygiene.MaxToolResultLines,
            hygiene.MaxToolResultBytes,
            hygiene.MaxToolResultTokens);
        var maxTokens = Math.Max(0, effective.MaxTokens);
        var lineCount = content.Count(static c => c == '\n') + 1;
        var overTokens = tokens > maxTokens;
        var overLines = effective.MaxLines > 0 && lineCount > effective.MaxLines;
        if (!overTokens && !overLines)
        {
            return tokens;
        }

        var capped = Math.Min(tokens, maxTokens);
        if (overLines && lineCount > effective.MaxLines)
        {
            var ratio = (double)effective.MaxLines / lineCount;
            capped = Math.Min(capped, Math.Max(64, (int)Math.Ceiling(tokens * ratio)));
        }

        return capped;
    }

    private static int EstimateToolCallsTokens(
        string? toolCallsJson,
        RequestHistoryHygieneSettings? hygiene,
        HashSet<string>? pairedToolCallIds)
    {
        var calls = AssistantToolCallsCodec.Deserialize(toolCallsJson);
        if (calls is not { Count: > 0 })
        {
            return 0;
        }

        var tokens = 0;
        foreach (var call in calls)
        {
            tokens += ToolCallOverhead;
            tokens += EstimateRawTextTokens(call.Name);
            tokens += EstimateRawTextTokens(call.Id);
            var clampArguments = hygiene is { Enabled: true }
                && pairedToolCallIds is not null
                && pairedToolCallIds.Contains(call.Id);
            foreach (var argument in call.Arguments)
            {
                tokens += EstimateRawTextTokens(argument.Key);
                tokens += clampArguments
                    ? EstimateClampedArgumentTokens(call.Name, argument.Key, argument.Value, hygiene!)
                    : EstimateRawTextTokens(argument.Value.GetRawText());
            }
        }

        return tokens;
    }

    private static int EstimateClampedArgumentTokens(
        string toolName,
        string key,
        System.Text.Json.JsonElement value,
        RequestHistoryHygieneSettings hygiene)
    {
        var rawTokens = EstimateRawTextTokens(value.GetRawText());
        // Hygiene only rewrites plain string arguments that are not continuity-critical.
        // publish_plan body is counted in full; a later approved plan may truncate it, which only
        // overestimates until the next request.
        if (value.ValueKind != System.Text.Json.JsonValueKind.String
            || RequestHistoryHygiene.KeepsArgumentVerbatim(toolName, key, preservePublishPlanBody: true))
        {
            return rawTokens;
        }

        var text = value.GetString() ?? string.Empty;
        var textTokens = EstimateRawTextTokens(text);
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        if (bytes <= hygiene.MaxToolArgumentStringBytes && textTokens <= hygiene.MaxToolArgumentStringTokens)
        {
            // Left untouched: the payload carries the original raw JSON.
            return rawTokens;
        }

        // Rewritten to a short omission notice; MaxToolArgumentStringTokens is a safe upper bound.
        return Math.Min(rawTokens, Math.Max(0, hygiene.MaxToolArgumentStringTokens));
    }
}
