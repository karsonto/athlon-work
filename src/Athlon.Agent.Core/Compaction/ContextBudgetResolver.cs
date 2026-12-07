using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Single entry point for resolving a context budget from the raw prompt surface plus whatever the
/// provider last measured.
///
/// <para>Two call sites used to compute this independently — the agent loop
/// (<c>CompactionTurnMiddleware</c>) and the UI's manual recalculation
/// (<c>SessionCompactionService.ComputeBudget</c>) — with different calibration multipliers and only
/// one of them honouring measured <c>prompt_tokens</c>. The composer occupancy meter therefore
/// disagreed with the pressure level depending on which path refreshed it last. Both now go through
/// here.</para>
/// </summary>
public static class ContextBudgetResolver
{
    /// <summary>
    /// Computes the budget and folds in the provider-reported prompt size when one is available.
    /// </summary>
    /// <param name="lastMeasurement">
    /// Last <c>prompt_tokens</c> reported for this session, or null when nothing was measured yet.
    /// </param>
    public static ContextBudgetSnapshot Resolve(
        string environmentPrompt,
        IReadOnlyList<ToolDefinition> tools,
        IReadOnlyList<ChatMessage> messages,
        ContextCompactionSettings compactionSettings,
        ModelSettings modelSettings,
        double calibrationMultiplier = 1.0,
        string? runtimeContext = null,
        PromptOccupancyTokens? promptOccupancy = null,
        PromptPressureMeasurement? lastMeasurement = null)
    {
        var budget = ContextBudgetCalculator.Compute(
            environmentPrompt,
            tools,
            messages,
            compactionSettings,
            modelSettings,
            calibrationMultiplier,
            runtimeContext,
            promptOccupancy);

        if (lastMeasurement is null
            || !TryEstimateAppendedSince(
                messages,
                lastMeasurement.AnchorMessageId,
                compactionSettings,
                calibrationMultiplier,
                out var appendedTokens))
        {
            return budget;
        }

        return ApplyPromptPressure(
            budget,
            lastMeasurement.PromptTokens,
            compactionSettings.PreferMeasuredPromptTokens,
            appendedTokens);
    }

    /// <summary>
    /// Estimates the messages appended after <paramref name="anchorMessageId"/>, i.e. the part of
    /// the next request the measurement has not seen yet (assistant reply, new tool results, a new
    /// user message). False when the anchor is gone: the history was rewritten after the
    /// measurement, so it no longer describes this payload.
    /// </summary>
    private static bool TryEstimateAppendedSince(
        IReadOnlyList<ChatMessage> messages,
        string? anchorMessageId,
        ContextCompactionSettings compactionSettings,
        double calibrationMultiplier,
        out int appendedTokens)
    {
        appendedTokens = 0;
        if (string.IsNullOrEmpty(anchorMessageId))
        {
            return true;
        }

        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (!string.Equals(messages[i].Id, anchorMessageId, StringComparison.Ordinal))
            {
                continue;
            }

            if (i == messages.Count - 1)
            {
                return true;
            }

            var appended = ConversationMessageFilters.WithoutCompactionAudits(
                messages.Skip(i + 1).ToList());
            appendedTokens = ContextTokenEstimator.Estimate(
                appended,
                compactionSettings.IncludeReasoningInModelContext,
                calibrationMultiplier,
                compactionSettings.MaxToolScreenshotsInModelContext,
                compactionSettings.RequestHistoryHygiene);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Replaces the estimated history with the measured one when the provider reported how large
    /// the real prompt was.
    ///
    /// <para><paramref name="preferMeasured"/> is the default: the measurement is what the API
    /// actually received, so it is authoritative for utilization. The subtraction is safe because
    /// <c>TotalUtilization = (FixedOverhead + EstimatedHistory) / UsablePromptWindow</c>; when
    /// <c>EstimatedHistory = actual - FixedOverhead</c> the numerator reduces to <c>actual</c>, so
    /// any error in the <c>FixedOverhead</c> estimate cancels out.</para>
    ///
    /// <para>When <paramref name="preferMeasured"/> is false the historical "floor" semantics apply:
    /// the measurement raises the estimate but never lowers it, keeping the estimator conservative if
    /// the measured value is suspected to lag behind newly appended history.</para>
    ///
    /// <para><paramref name="appendedTokens"/> is the estimate for messages appended after the
    /// measured request; without it the utilization lags one round behind, which misses the
    /// compaction trigger exactly when a large tool result has just arrived.</para>
    /// </summary>
    public static ContextBudgetSnapshot ApplyPromptPressure(
        ContextBudgetSnapshot budget,
        int? lastPromptTokens,
        bool preferMeasured = true,
        int appendedTokens = 0)
    {
        if (lastPromptTokens is not > 0)
        {
            return budget;
        }

        var historyFromActual = Math.Max(0, lastPromptTokens.Value + Math.Max(0, appendedTokens) - budget.FixedOverhead);
        if (!preferMeasured && historyFromActual <= budget.EstimatedHistory)
        {
            return budget;
        }

        return budget.WithHistoryEstimate(historyFromActual, budget.HistoryBudget);
    }
}
