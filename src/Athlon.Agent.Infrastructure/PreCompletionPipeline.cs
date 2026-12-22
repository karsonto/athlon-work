using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Infrastructure;

/// <summary>
/// Turn-prep: truncate oversized tool args, then a single CONTEXT CHECKPOINT when utilization / force requires it.
/// </summary>
public sealed class PreCompletionPipeline(
    IConversationCompactor conversationCompactor,
    AppSettings settings,
    IAppLogger logger) : IPreCompletionPipeline
{
    private readonly IAppLogger _logger = logger.ForContext("PreCompletionPipeline");

    public async Task<AgentSession> RunAsync(
        AgentSession session,
        PreCompletionOptions? options = null,
        CompactionRuntimeContext? runtimeContext = null,
        CancellationToken cancellationToken = default)
    {
        options ??= PreCompletionOptions.Default;
        var isManualCompact = options.Strategy == CompactionStrategy.ManualCompact;

        if (!options.AllowConversationCompact)
        {
            return session;
        }

        var cfg = settings.ContextCompaction;
        if (!cfg.Enabled && !options.ForceConversationCompact)
        {
            return session;
        }

        var budgetBeforePrune = runtimeContext?.Budget;
        session = ApplyTruncateArgsIfNeeded(session, options, cfg, ref runtimeContext);

        var conversation = ConversationMessageFilters.WithoutCompactionAudits(session.Messages);
        if (conversation.Count == 0)
        {
            return session;
        }

        // Manual compact and model-requested compact still summarize after prune.
        // Forced overflow / middle-cut still runs when the estimate never reached the target
        // (the provider already returned context_length). It is skipped only when truncation
        // itself dropped utilization from the target down to below it.
        var compactDespitePrune = isManualCompact || options.ApplyEvenWhenBelowThreshold;
        var executionForce = options.ForceConversationCompact || runtimeContext?.ForceOverflow == true;
        ContextPressureLevel pressure;
        ContextBudgetSnapshot? budget = runtimeContext?.Budget;

        if (cfg.DynamicCompaction.Enabled && budget is { } dynamicBudget)
        {
            var targetUtilization = ContextPressureEvaluator.ResolveCompactThreshold(cfg.DynamicCompaction);
            // Truncation may already have brought utilization back under the trigger, in which case
            // a summary would free nothing worth its cost. Decide on the re-measured budget rather
            // than on a before/after crossing test: the budget in hand is the one the request will
            // actually be built from, so it is what the decision must use.
            var measuredBelowTarget = dynamicBudget.TotalUtilization < targetUtilization;
            // Skip a forced checkpoint only when truncation itself crossed back under the
            // trigger. Provider overflow still compact when the local estimate was already
            // under the target: the API already rejected the payload.
            var pruneDroppedBelowTarget = budgetBeforePrune is { } beforePrune
                && beforePrune.TotalUtilization >= targetUtilization
                && measuredBelowTarget;
            var honorForcedCompact = executionForce && !pruneDroppedBelowTarget;
            pressure = ContextPressureEvaluator.Evaluate(
                dynamicBudget,
                cfg.DynamicCompaction,
                forceOverflow: honorForcedCompact && runtimeContext?.ForceOverflow == true);

            if (!compactDespitePrune
                && !honorForcedCompact
                && !ContextPressureEvaluator.ShouldCompact(
                    dynamicBudget,
                    conversation,
                    cfg,
                    pressure,
                    force: false))
            {
                return session;
            }

            if (ContextPressureEvaluator.IsFixedOverheadDominating(dynamicBudget, cfg)
                && (executionForce || pressure is ContextPressureLevel.Critical or ContextPressureLevel.Overflow))
            {
                CompactionDecisionLog.Write(
                    _logger,
                    sink: null,
                    session.Id,
                    outcome: "skipped",
                    reason: "fixed_overhead_dominates",
                    pressure: pressure,
                    tokensBefore: dynamicBudget.EstimatedHistory);
            }

            var plan = DynamicCompactionPlan.Create(
                pressure,
                dynamicBudget,
                conversation,
                cfg,
                compactDespitePrune || honorForcedCompact);
            if (isManualCompact)
            {
                plan = plan with { ApplyConversationCompact = true };
            }

            if (!plan.ApplyConversationCompact)
            {
                return session;
            }

            // One pass may not bring utilization under the trigger: the retained tail alone can
            // exceed it, or the summary can replace a span that was already mostly checkpoints.
            // Each extra pass re-measures the session first, so a pass that freed nothing is not
            // repeated blindly and the budget the decision uses is never stale.
            var executed = false;
            for (var attempt = 0; attempt <= Math.Max(0, cfg.CompactionRetryLimit); attempt++)
            {
                var compactResult = await conversationCompactor.CompactIfNeededAsync(
                    session,
                    new CompactionExecutionRequest(
                        options.CompactionKind,
                        executionForce,
                        options.EmitCompactionAudit,
                        options.Strategy,
                        runtimeContext,
                        plan),
                    cancellationToken).ConfigureAwait(false);

                if (!compactResult.Compacted)
                {
                    break;
                }

                executed = true;
                session = compactResult.Session;
                var remeasured = ContextBudgetCalculator.RecomputeHistory(
                    dynamicBudget,
                    session.Messages,
                    cfg,
                    runtimeContext?.CalibrationMultiplier ?? 1.0);
                if (remeasured.TotalUtilization < targetUtilization)
                {
                    break;
                }
            }

            if (executed)
            {
                _logger.Information(
                    "Checkpoint applied for session {SessionId} at pressure {Pressure}",
                    session.Id,
                    pressure);
            }

            return session;
        }

        // Without dynamic compaction there is no measured budget, so there is no trigger to
        // evaluate. A force or manual request still reaches the compactor, which compacts on
        // `request.Force` alone; a proactive pass has nothing to measure and does nothing.
        return session;
    }

    private static AgentSession ApplyTruncateArgsIfNeeded(
        AgentSession session,
        PreCompletionOptions options,
        ContextCompactionSettings cfg,
        ref CompactionRuntimeContext? runtimeContext)
    {
        if (!options.AllowTruncateArgs || !cfg.TruncateArgs.Enabled)
        {
            return session;
        }

        // Ephemeral only: re-measure utilization with truncated tool args, but do NOT rewrite
        // session.Messages / events. Durable history mutations go through the event log (ADR 0003 /
        // DSH); in-place truncate fought SyncModelCache / ResolveModel and is removed.
        // Outbound payload shrink remains RequestHistoryHygiene on the API builder.
        var forced = options.ForceConversationCompact
            || options.Strategy == CompactionStrategy.ManualCompact
            || runtimeContext?.ForceOverflow == true;
        if (!forced
            && runtimeContext is { } pressureContext
            && cfg.DynamicCompaction.Enabled
            && ContextPressureEvaluator.Evaluate(pressureContext.Budget, cfg.DynamicCompaction) < ContextPressureLevel.High)
        {
            return session;
        }

        var protectFromIndex = forced ? int.MaxValue : FindActiveTurnStart(session.Messages);
        var truncate = TruncateArgsService.Apply(session.Messages, cfg, protectFromIndex);
        if (!truncate.Changed || runtimeContext is not { } ctx)
        {
            return session;
        }

        var budget = ContextBudgetCalculator.RecomputeHistory(
            ctx.Budget,
            truncate.Messages,
            cfg,
            ctx.CalibrationMultiplier);
        runtimeContext = ctx with { Budget = budget };
        return session;
    }

    private static int FindActiveTurnStart(IReadOnlyList<ChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (CheckpointHistoryBuilder.IsRetainableUserMessage(messages[i]))
            {
                return i + 1;
            }
        }

        return messages.Count;
    }
}