using Athlon.Agent.Core;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Infrastructure.BehaviorReport;
using Athlon.Agent.Core.RuntimeDiagnostics;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Athlon.Agent.Infrastructure;

public sealed partial class ConversationCompactor(
    AppSettings settings,
    IAgentModelClient modelClient,
    IFileStorageService storage,
    ISessionUsageAccumulator sessionUsageAccumulator,
    IAppLogger logger,
    IAgentRunContextAccessor? runContextAccessor = null,
    IRuntimeDiagnosticEventSink? runtimeDiagnosticEventSink = null,
    ICompactionSurfaceStore? surfaceStore = null,
    ISessionEventStore? eventStore = null) : IConversationCompactor
{
    private static readonly TimeSpan SummaryFailureBaseCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SummaryFailureMaxCooldown = TimeSpan.FromMinutes(10);

    private readonly IAppLogger _logger = logger.ForContext("ConversationCompactor");
    private readonly IAgentRunContextAccessor? _runContextAccessor = runContextAccessor;
    private readonly IRuntimeDiagnosticEventSink? _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;
    private readonly ICompactionSurfaceStore? _surfaceStore = surfaceStore;
    private readonly ISessionEventStore _eventStore = eventStore ?? NullSessionEventStore.Instance;

    // Without a backoff a failing summary model is retried before every model round.
    private readonly ConcurrentDictionary<string, SummaryFailureState> _summaryFailures = new(StringComparer.Ordinal);

    private sealed record SummaryFailureState(int Failures, DateTimeOffset RetryAfter);

    public async Task<ConversationCompactResult> CompactIfNeededAsync(
        AgentSession session,
        CompactionExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        var cfg = settings.ContextCompaction;
        var conversation = ConversationMessageFilters.WithoutHandoffNotes(
            ConversationMessageFilters.WithoutCompactionAudits(session.Messages));
        if (conversation.Count == 0)
        {
            return new ConversationCompactResult(session, false);
        }

        var isManualCompact = request.Strategy == CompactionStrategy.ManualCompact;
        var estimatedTokens = ContextTokenEstimator.ResolveEffectiveEstimate(
            conversation,
            cfg,
            request.RuntimeContext?.Budget,
            request.RuntimeContext?.RawHistoryEstimate);
        var pressure = request.Plan?.Pressure ?? ContextPressureLevel.Normal;
        // The checkpoint trigger is the measured-utilization threshold. Without a runtime budget
        // there is nothing to measure against, so only an explicit force or manual request compacts.
        var shouldCompact = isManualCompact
            || request.Force
            || (request.RuntimeContext is { } runtime
                && ContextPressureEvaluator.ShouldCompact(
                    runtime.Budget,
                    conversation,
                    cfg,
                    pressure,
                    request.Force));

        if (!shouldCompact)
        {
            return new ConversationCompactResult(session, false);
        }

        if (request.RuntimeContext?.Budget is { } budgetSnap
            && ContextPressureEvaluator.IsFixedOverheadDominating(budgetSnap, cfg))
        {
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "fixed_overhead_dominates",
                pressure: pressure,
                tokensBefore: estimatedTokens,
                keepBudget: request.Plan?.RetainUserTokenBudget);
            return new ConversationCompactResult(session, false);
        }

        var runtimeBudget = request.RuntimeContext?.Budget;
        var retainBudget = request.Plan?.RetainUserTokenBudget
            ?? CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(cfg, pressure, request.Force, runtimeBudget);

        if (!request.Force
            && !isManualCompact
            && pressure != ContextPressureLevel.Overflow
            && _summaryFailures.TryGetValue(session.Id, out var failure)
            && DateTimeOffset.UtcNow < failure.RetryAfter)
        {
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "summary_cooldown",
                pressure: pressure,
                tokensBefore: estimatedTokens,
                keepBudget: retainBudget);
            return new ConversationCompactResult(session, false);
        }
        // Handoff note already carries the task skeleton (goal / decisions / next step). When it
        // is present, replace the whole conversation with summary + note — do not keep a
        // pairing-safe active-turn tail that can dwarf the retain budget.
        var handoffMessage = await LoadHandoffMessageAsync(session.Id, cancellationToken).ConfigureAwait(false);

        // Checkpoint plans retain recent user turns by token budget. A direct compact with no
        // plan still uses the legacy KeepMessages cutoff so the tail is a message count, not an
        // extra retained user plus that tail. Forced and manual compacts keep TrySplit so a
        // thread shorter than KeepMessages can still shed a prefix.
        CompactRangeSelector.CompactRange? split;
        if (handoffMessage is not null)
        {
            split = CompactRangeSelector.SelectAll(conversation, requirePairingBalance: false);
        }
        else if (request.Plan is null && !request.Force && !isManualCompact)
        {
            split = CompactRangeSelector.SelectByKeepMessages(conversation, estimatedTokens, cfg);
        }
        else
        {
            split = CompactRangeSelector.SelectByBudgets(
                conversation,
                retainBudget,
                cfg.KeepMessages,
                CheckpointHistoryBuilder.ResolveRetainTailTokenBudget(cfg, pressure, request.Force, runtimeBudget),
                cfg.RequestHistoryHygiene);
            if (split is null && isManualCompact)
            {
                split = CompactRangeSelector.SelectAll(conversation);
            }
        }
        if (split is null || split.PrefixToSummarize.Count == 0)
        {
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "cutoff_zero",
                pressure: pressure,
                tokensBefore: estimatedTokens,
                keepBudget: retainBudget);
            return new ConversationCompactResult(session, false);
        }

        // Forced, manual and provider-overflow compacts always try; a proactive one is skipped
        // when it cannot bring utilization under the trigger, or it would repeat every round.
        if (!request.Force
            && !isManualCompact
            && pressure != ContextPressureLevel.Overflow
            && request.Plan is not null
            && runtimeBudget is not null
            && cfg.DynamicCompaction.Enabled)
        {
            var multiplier = request.RuntimeContext?.CalibrationMultiplier ?? 1.0;
            if (CompactRangeSelector.OnlyReplacesCheckpoints(split))
            {
                CompactionDecisionLog.Write(
                    _logger,
                    _runtimeDiagnosticEventSink,
                    session.Id,
                    outcome: "skipped",
                    reason: "nothing_new_to_summarize",
                    pressure: pressure,
                    tokensBefore: estimatedTokens,
                    keepBudget: retainBudget);
                return new ConversationCompactResult(session, false);
            }

            // Handoff-backed SummarizeAll already dropped the verbatim tail — do not re-widen
            // via Overflow retain budgets when the projection is still high.
            if (handoffMessage is null)
            {
                var projectedUtilization = ProjectUtilizationAfter(
                    split, handoffMessage, runtimeBudget, cfg, multiplier);
                if (projectedUtilization >= cfg.DynamicCompaction.TargetUtilization)
                {
                    var tighterRetainBudget = CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(
                        cfg, ContextPressureLevel.Overflow, force: true, runtimeBudget);
                    var tighter = CompactRangeSelector.SelectByBudgets(
                        conversation,
                        tighterRetainBudget,
                        cfg.KeepMessages,
                        CheckpointHistoryBuilder.ResolveRetainTailTokenBudget(
                            cfg, ContextPressureLevel.Overflow, force: true, runtimeBudget),
                        cfg.RequestHistoryHygiene);
                    var tighterProjected = tighter is null || CompactRangeSelector.OnlyReplacesCheckpoints(tighter)
                        ? double.MaxValue
                        : ProjectUtilizationAfter(tighter, handoffMessage, runtimeBudget, cfg, multiplier);
                    if (tighterProjected >= cfg.DynamicCompaction.TargetUtilization)
                    {
                        CompactionDecisionLog.Write(
                            _logger,
                            _runtimeDiagnosticEventSink,
                            session.Id,
                            outcome: "skipped",
                            reason: "compaction_ineffective",
                            pressure: pressure,
                            tokensBefore: estimatedTokens,
                            projectedAfter: (int)(Math.Min(projectedUtilization, tighterProjected)
                                * runtimeBudget.UsablePromptWindow),
                            keepBudget: retainBudget);
                        return new ConversationCompactResult(session, false);
                    }

                    split = tighter!;
                    retainBudget = tighterRetainBudget;
                }
            }
        }

        var prefix = split.PrefixToSummarize;
        var retainedTail = split.RetainedUsers.Concat(split.PairingTail).ToList();
        // PrefixToSummarize includes retained users so the summary covers the turns between
        // them. The model surface still keeps those users verbatim: shadow only the messages
        // the checkpoint actually replaces.
        var retainedIds = split.RetainedUsers
            .Select(message => message.Id)
            .ToHashSet(StringComparer.Ordinal);
        var shadowed = prefix.Where(message => !retainedIds.Contains(message.Id)).ToList();
        if (shadowed.Count == 0)
        {
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "cutoff_zero",
                pressure: pressure,
                tokensBefore: estimatedTokens,
                keepBudget: retainBudget);
            return new ConversationCompactResult(session, false);
        }
        var originalCount = conversation.Count;
        var tokensBefore = estimatedTokens;

        string? transcriptPath = null;
        if (cfg.OffloadBeforeCompact)
        {
            transcriptPath = await storage.SaveTranscriptAsync(session.Id, session.Messages, cancellationToken);
        }
        var summaryRequest = BuildSummaryRequest(
            prefix,
            cfg,
            request,
            mustPreserve: null,
            request.EmitAudit,
            handoffMessage is not null,
            out var summaryInputCharsBefore,
            out var summaryInputCharsAfter,
            out var hygieneSavingsEstimate);

        var (summary, usedTemplate) = await SummarizeWithRetryAsync(
            session,
            prefix,
            cfg,
            pressure,
            request.Force,
            summaryRequest,
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(summary))
        {
            RecordSummaryFailure(session.Id);
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "summary_failed",
                pressure: pressure,
                cutoff: split.SummarizedEndExclusive,
                tokensBefore: tokensBefore,
                keepBudget: retainBudget);
            return new ConversationCompactResult(session, false);
        }

        _summaryFailures.TryRemove(session.Id, out _);
        var summaryMessage = SummaryMessageBuilder.CreateSummaryPlaceholder(
            summary,
            transcriptPath,
            handoffAttached: handoffMessage is not null);

        // A summary that is not smaller than the span it replaces frees nothing: the next request
        // is just as large, so the caller's pressure check fails again and the next round pays for
        // another summary call. deepseek-harness rejects this outright; here it is reported as a
        // skip because compaction runs before every model round and throwing would abort the turn.
        //
        // Both sides are priced with the same estimator and the same hygiene settings: comparing
        // a hygiene-priced replacement against a raw prefix would flag healthy compactions.
        var prefixTokensBefore = ContextTokenEstimator.Estimate(
            prefix,
            cfg.IncludeReasoningInModelContext,
            hygiene: cfg.RequestHistoryHygiene);
        var replacementTokens = EstimateCompactedTokens(
            summaryMessage,
            retainedTail,
            cfg,
            handoffMessage);
        if (replacementTokens >= prefixTokensBefore)
        {
            RecordSummaryFailure(session.Id);
            CompactionDecisionLog.Write(
                _logger,
                _runtimeDiagnosticEventSink,
                session.Id,
                outcome: "skipped",
                reason: "summary_not_smaller",
                pressure: pressure,
                cutoff: split.SummarizedEndExclusive,
                tailMessages: retainedTail.Count,
                tokensBefore: prefixTokensBefore,
                projectedAfter: replacementTokens,
                keepBudget: retainBudget);
            return new ConversationCompactResult(session, false);
        }

        var utilization = request.RuntimeContext?.Budget.TotalUtilization;
        ChatMessage? auditMessage = null;
        if (request.EmitAudit)
        {
            var auditContent = CompactionMessageContent.CreateConversationCompact(
                tokensBefore,
                EstimateCompactedTokens(summaryMessage, retainedTail, cfg, handoffMessage),
                originalCount,
                transcriptPath,
                summary,
                request.Strategy,
                [CompactionLayer.ConversationCompact],
                pressure,
                utilization,
                summaryInputCharsBefore,
                summaryInputCharsAfter,
                hygieneSavingsEstimate);
            auditMessage = CompactionMessageContent.CreateCompactionMessage(auditContent);
        }

        var tokensAfterPreview = EstimateCompactedTokens(summaryMessage, retainedTail, cfg, handoffMessage);

        await storage.SaveContextSummaryAsync(
            new ContextSummary(
                IdGen.NewId(),
                session.Id,
                summary,
                originalCount,
                DateTimeOffset.UtcNow),
            cancellationToken);

        // Event log is the only history write: replace, then append audit/handoff, then project cache.
        await RecordReplaceEventAsync(
                session.Id,
                session.Messages,
                summaryMessage,
                shadowed,
                cancellationToken)
            .ConfigureAwait(false);
        if (auditMessage is not null)
        {
            await AppendModelMessageEventAsync(session.Id, auditMessage, cancellationToken)
                .ConfigureAwait(false);
        }

        if (handoffMessage is not null)
        {
            await AppendModelMessageEventAsync(session.Id, handoffMessage, cancellationToken)
                .ConfigureAwait(false);
        }

        var events = await _eventStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        if (events.Count == 0)
        {
            throw new InvalidOperationException(
                "Compaction replace did not persist to the event log; refusing to clear Messages.");
        }

        var projected = SurfaceProjector.ProjectModelSurface(events);
        if (!projected.Any(SummaryMessageBuilder.IsSummaryMessage))
        {
            throw new InvalidOperationException(
                "Compaction event log projection is missing the Summary checkpoint.");
        }

        session = session.WithMessages(projected);
        sessionUsageAccumulator.RecordCompaction(session.Id, tokensBefore, tokensAfterPreview);

        // Record which messages this checkpoint replaced before anything else can fail. The session
        // no longer mentions them, so without this the only trace is the transcript sidecar and the
        // summary text; with it, "what did this checkpoint swallow" is answerable by id.
        await RecordSurfaceAsync(
            session.Id,
            summaryMessage,
            prefix,
            retainedTail,
            tokensBefore,
            tokensAfterPreview,
            request,
            cancellationToken).ConfigureAwait(false);

        try
        {
            BehaviorEventManager.Instance.Record(
                BehaviorEventIds.Context,
                BehaviorEventTypes.Event,
                BehaviorEventIds.Context,
                new Dictionary<string, object?>
                {
                    ["action"] = "compaction",
                    ["session_id"] = session.Id,
                    ["tokens_before"] = tokensBefore,
                    ["tokens_after"] = tokensAfterPreview,
                    ["savings"] = Math.Max(0, tokensBefore - tokensAfterPreview)
                });
        }
        catch
        {
            // ignore
        }

        var summaryCount = session.Messages.Count(SummaryMessageBuilder.IsSummaryMessage);
        if (summaryCount >= Math.Max(1, cfg.CompactionQualityWarnAfterCount))
        {
            _logger.Warning(
                "Session {SessionId} has {SummaryCount} compaction checkpoints; long multi-compact threads may lose accuracy",
                session.Id,
                summaryCount);
        }

        _logger.Information(
            "Checkpointed session {SessionId} from {OriginalCount} to {ResultCount} messages (kind {Kind}, force {Force})",
            session.Id,
            originalCount,
            session.Messages.Count,
            request.Kind,
            request.Force);

        CompactionDecisionLog.Write(
            _logger,
            _runtimeDiagnosticEventSink,
            session.Id,
            outcome: usedTemplate ? "template" : "compacted",
            reason: usedTemplate ? "summary_failed" : "ok",
            pressure: pressure,
            cutoff: split.SummarizedEndExclusive,
            tailMessages: retainedTail.Count,
            tokensBefore: tokensBefore,
            projectedAfter: tokensAfterPreview,
            keepBudget: retainBudget);

        return new ConversationCompactResult(session, true);
    }

    /// <summary>
    /// Utilization the compacted history would have on the estimate path (the stored measurement is
    /// dropped after a compaction), counting the summary at its full output budget.
    /// </summary>
    private static double ProjectUtilizationAfter(
        CompactRangeSelector.CompactRange split,
        ChatMessage? handoffMessage,
        ContextBudgetSnapshot budget,
        ContextCompactionSettings cfg,
        double calibrationMultiplier)
    {
        var kept = new List<ChatMessage>(split.RetainedUsers.Count + split.PairingTail.Count + 1);
        if (handoffMessage is not null)
        {
            kept.Add(handoffMessage);
        }

        kept.AddRange(split.RetainedUsers);
        kept.AddRange(split.PairingTail);
        var history = ContextTokenEstimator.Estimate(
                kept,
                cfg.IncludeReasoningInModelContext,
                calibrationMultiplier,
                cfg.MaxToolScreenshotsInModelContext,
                cfg.RequestHistoryHygiene)
            + cfg.SummaryMaxTokens;
        return (double)(budget.FixedOverhead + history) / budget.UsablePromptWindow;
    }

    private void RecordSummaryFailure(string sessionId) =>
        _summaryFailures.AddOrUpdate(
            sessionId,
            _ => new SummaryFailureState(1, DateTimeOffset.UtcNow + SummaryFailureBaseCooldown),
            (_, previous) =>
            {
                var failures = previous.Failures + 1;
                var cooldown = TimeSpan.FromTicks(Math.Min(
                    SummaryFailureMaxCooldown.Ticks,
                    SummaryFailureBaseCooldown.Ticks * (1L << Math.Min(failures - 1, 10))));
                return new SummaryFailureState(failures, DateTimeOffset.UtcNow + cooldown);
            });

    private async Task<(string Summary, bool UsedTemplate)> SummarizeWithRetryAsync(
        AgentSession session,
        IReadOnlyList<ChatMessage> prefix,
        ContextCompactionSettings cfg,
        ContextPressureLevel pressure,
        bool force,
        AgentModelRequest summaryRequest,
        CancellationToken cancellationToken)
    {
        var allowTemplate = cfg.EnableTemplateSummaryOnOverflowFailure
            && pressure == ContextPressureLevel.Overflow;
        var maxAttempts = allowTemplate ? 2 : 1;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var summaryAttemptId = IdGen.NewId();
            var summaryStopwatch = Stopwatch.StartNew();
            try
            {
                var summaryResponse = await modelClient.CompleteAsync(
                    summaryRequest,
                    cancellationToken: cancellationToken);
                var usage = ModelUsageAccounting.Resolve(summaryRequest, summaryResponse);
                summaryStopwatch.Stop();
                sessionUsageAccumulator.RecordCall(
                    session.Id, summaryAttemptId, ModelCallPurpose.Summary, usage);
                await storage.AppendAttemptEventAsync(
                    session.Id,
                    new AgentAttemptEvent(
                        DateTimeOffset.UtcNow, summaryAttemptId, session.Id, session.Id,
                        AgentAttemptKind.Model, ModelCallPurpose.Summary, null,
                        ToolCatalogFingerprint.Compute(summaryRequest.Tools), session.ModelName,
                        usage.PromptTokens ?? 0, usage.CompletionTokens ?? 0, "success", null,
                        summaryStopwatch.ElapsedMilliseconds),
                    cancellationToken).ConfigureAwait(false);

                var text = summaryResponse.Content.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return (text, false);
                }

                _logger.Warning(
                    "Summarization returned empty content for session {SessionId} (attempt {Attempt})",
                    session.Id,
                    attempt);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                summaryStopwatch.Stop();
                var context = _runContextAccessor?.Current;
                var promptTokens = ContextTokenEstimator.EstimateModelRequest(summaryRequest);
                sessionUsageAccumulator.RecordCall(
                    session.Id,
                    summaryAttemptId,
                    ModelCallPurpose.Summary,
                    new ModelUsage(promptTokens, 0, promptTokens));
                await storage.AppendAttemptEventAsync(
                    session.Id,
                    new AgentAttemptEvent(
                        DateTimeOffset.UtcNow, summaryAttemptId, session.Id, session.Id,
                        AgentAttemptKind.Model, ModelCallPurpose.Summary, null,
                        ToolCatalogFingerprint.Compute(summaryRequest.Tools), session.ModelName,
                        promptTokens, 0, "failure",
                        ex.GetType().Name, summaryStopwatch.ElapsedMilliseconds),
                    CancellationToken.None).ConfigureAwait(false);
                _logger.Error(ex, "Summarization LLM call failed for session {SessionId} (attempt {Attempt})", session.Id, attempt);

                var evt = new RuntimeDiagnosticEvent(
                    eventId: "",
                    ts: default,
                    sequence: 0,
                    sessionId: session.Id,
                    runId: context?.RunId,
                    turnId: null,
                    attemptId: summaryAttemptId,
                    parentAttemptId: null,
                    toolCallId: null,
                    messageId: null,
                    component: RuntimeDiagnosticComponent.Compaction,
                    phase: RuntimeDiagnosticPhase.Persist,
                    eventType: "compaction.summary_failed",
                    severity: RuntimeDiagnosticSeverity.Error,
                    errorCode: RuntimeDiagnosticErrorCodes.CompactionSummaryFailed,
                    message: ex.Message);
                if (_runtimeDiagnosticEventSink is { } sink)
                {
                    await sink.EnqueueAsync(evt, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        if (allowTemplate)
        {
            var template = TemplateSummaryBuilder.Build(prefix, cfg, mustPreserveAppendix: null);
            if (!string.IsNullOrWhiteSpace(template))
            {
                return (template, true);
            }
        }

        return (string.Empty, false);
    }
}
