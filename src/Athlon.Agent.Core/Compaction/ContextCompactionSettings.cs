using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Core.Compaction;

public sealed class ContextCompactionSettings
{
    /// <summary>Master switch. When false, proactive compaction is skipped (API overflow retry still runs).</summary>
    public bool Enabled { get; set; } = true;

    public int ContextWindowTokens { get; set; } = 131_072;

    /// <summary>Message-count floor for the retained-tail walk; the checkpoint path budget is <see cref="RetainRecentUserMaxTokens"/>.</summary>
    public int KeepMessages { get; set; } = 20;

    public bool OffloadBeforeCompact { get; set; } = true;

    /// <summary>
    /// When false (default), plain assistant replies omit <c>ReasoningContent</c> from API history
    /// and compaction token estimates. Assistant messages with <c>tool_calls</c> still include
    /// reasoning so tool loops can continue.
    /// </summary>
    public bool IncludeReasoningInModelContext { get; set; }

    public int MaxToolScreenshotsInModelContext { get; set; } = 2;

    /// <summary>
    /// Retained for settings.json deserialize compatibility only. Compaction always uses
    /// <see cref="ConversationCompactionDefaults.DefaultSummaryPrompt"/>.
    /// </summary>
    public string SummaryPrompt { get; set; } = ConversationCompactionDefaults.DefaultSummaryPrompt;

    public int MaxConversationCharsForSummary { get; set; } = 200_000;

    public int SummaryMaxTokens { get; set; } = 4_096;

    /// <summary>Max approx tokens of recent real user messages retained after a checkpoint (Codex-style).</summary>
    public int RetainRecentUserMaxTokens { get; set; } = 20_000;

    /// <summary>Tighter user retention budget for Overflow / Force checkpoints.</summary>
    public int OverflowRetainRecentUserMaxTokens { get; set; } = 8_000;

    /// <summary>
    /// Max approx tokens of the active turn (assistant/tool messages after the newest real user
    /// message) kept verbatim after a checkpoint. Older rounds of that turn go into the summary.
    /// </summary>
    public int RetainActiveTurnTailMaxTokens { get; set; } = 16_000;

    /// <summary>Tighter active-turn tail budget for Overflow / Force checkpoints.</summary>
    public int OverflowRetainActiveTurnTailMaxTokens { get; set; } = 6_000;

    /// <summary>Warn when a session has at least this many compaction summaries (quality may degrade).</summary>
    public int CompactionQualityWarnAfterCount { get; set; } = 2;

    public ToolResultEvictionSettings ToolResultEviction { get; set; } = new();

    public DynamicCompactionSettings DynamicCompaction { get; set; } = new();

    /// <summary>When true, Overflow summary LLM failure falls back to a deterministic template summary.</summary>
    public bool EnableTemplateSummaryOnOverflowFailure { get; set; } = true;

    /// <summary>
    /// Extra checkpoint passes after the first one while measured utilization is still at or above
    /// the trigger. Each pass re-measures the session, so a pass that frees nothing is not repeated
    /// blindly. Defaults to <c>1</c>, matching deepseek-harness <c>compactionRetries</c>.
    /// </summary>
    public int CompactionRetryLimit { get; set; } = 1;

    /// <summary>
    /// When FixedOverhead / UsablePromptWindow is at or above this ratio, history compaction cannot
    /// free the window; callers should skip empty LLM summary attempts.
    /// </summary>
    public double FixedOverheadDominatesRatio { get; set; } = 0.85;

    /// <summary>
    /// Prefer the provider-reported <c>prompt_tokens</c> over the character-based estimate when
    /// resolving context utilization.
    /// </summary>
    public bool PreferMeasuredPromptTokens { get; set; } = true;

    public RequestHistoryHygieneSettings RequestHistoryHygiene { get; set; } = CreateDefaultHistoryHygiene();

    public TruncateArgsSettings TruncateArgs { get; set; } = new();

    public ToolStormSettings ToolStorm { get; set; } = new();

    /// <summary>
    /// Reports a retention budget that cannot leave room under the trigger, i.e. every checkpoint
    /// would hand back a history that immediately re-triggers. deepseek-harness rejects this at load
    /// time; Athlon settings deserialize from a user file, so the caller decides whether to fail the
    /// load or warn instead of throwing during deserialization.
    /// </summary>
    /// <param name="contextWindow">Effective context window in tokens.</param>
    /// <param name="reservedOutput">Completion tokens reserved by the routed request.</param>
    /// <returns>A human-readable problem description, or null when the configuration is usable.</returns>
    public string? FindRetentionOverflowProblem(int contextWindow, int reservedOutput)
    {
        if (contextWindow <= 0)
        {
            return null;
        }

        var dynamic = DynamicCompaction;
        var messageBudget = contextWindow - Math.Max(0, reservedOutput);
        if (messageBudget <= 0)
        {
            return $"context window {contextWindow} reserves {reservedOutput} output tokens, leaving no message budget";
        }

        // Mirror ContextBudgetCalculator.Compute so the check reports the ratio actually enforced.
        var pressureBudget = Math.Max(0, messageBudget - Math.Max(0, dynamic.HeadroomTokens));
        var thresholdTokens = (int)Math.Floor(Math.Min(contextWindow * dynamic.TargetUtilization, pressureBudget));
        var retainTokens = Math.Max(RetainRecentUserMaxTokens, RetainActiveTurnTailMaxTokens);
        return retainTokens >= thresholdTokens
            ? $"retain budget {retainTokens} tokens is at or above the trigger {thresholdTokens} tokens "
              + $"(window {contextWindow}, output {reservedOutput}, headroom {dynamic.HeadroomTokens}); "
              + "checkpoints would re-trigger immediately"
            : null;
    }

    private static RequestHistoryHygieneSettings CreateDefaultHistoryHygiene()
    {
        var settings = new RequestHistoryHygieneSettings();
        var limit = new ToolResultLimit(
            ComputerUseSettingsDefaults.ObservationResultMaxLines,
            ComputerUseSettingsDefaults.ObservationResultMaxBytes,
            ComputerUseSettingsDefaults.ObservationResultMaxTokens);
        foreach (var toolName in ComputerUseToolNames.All)
        {
            settings.ToolResultOverrides[toolName] = limit;
        }

        return settings;
    }
}

public sealed class ToolResultEvictionSettings
{
    public bool Enabled { get; set; } = true;

    public int MaxResultChars { get; set; } = 80_000;

    public int PreviewChars { get; set; } = 2_000;

    public List<string> ExcludedToolNames { get; set; } =
    [
        "file_write",
        "file_edit",
        "grep_files",
        "glob_files",
        "file_list"
    ];
}
