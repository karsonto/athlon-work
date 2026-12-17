using Athlon.Agent.Core;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Compaction;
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
    IRuntimeDiagnosticEventSink? runtimeDiagnosticEventSink = null) : IConversationCompactor
{
    private static readonly TimeSpan SummaryFailureBaseCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SummaryFailureMaxCooldown = TimeSpan.FromMinutes(10);

    private readonly IAppLogger _logger = logger.ForContext("ConversationCompactor");
    private readonly IAgentRunContextAccessor? _runContextAccessor = runContextAccessor;
    private readonly IRuntimeDiagnosticEventSink? _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;

    // Without a backoff a failing summary model is retried before every model round.
    private readonly ConcurrentDictionary<string, SummaryFailureState> _summaryFailures = new(StringComparer.Ordinal);

    private sealed record SummaryFailureState(int Failures, DateTimeOffset RetryAfter);

    public async Task<ConversationCompactResult> CompactIfNeededAsync(
        AgentSession session,
        CompactionExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Strategy == CompactionStrategy.MiddleCutOnRetrySkipped)
        {
            return await ApplyMiddleCutCompactAsync(session, request, cancellationToken).ConfigureAwait(false);
        }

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
        var shouldCompact = isManualCompact
            || (request.RuntimeContext is { } runtime && cfg.DynamicCompaction.Enabled
                ? ContextPressureEvaluator.ShouldCompact(
                    runtime.Budget,
                    conversation,
                    cfg,
                    pressure,
                    request.Force)
                : ConversationCutoffPlanner.ShouldCompact(conversation, estimatedTokens, cfg, request.Force));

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
        CheckpointHistoryBuilder.CheckpointSplit? split;
        if (handoffMessage is not null)
        {
            split = CheckpointHistoryBuilder.SummarizeAll(conversation, requirePairingBalance: false);
        }
        else if (request.Plan is null && !request.Force && !isManualCompact)
        {
            split = SplitByLegacyKeepMessages(conversation, estimatedTokens, cfg);
        }
        else
        {
            split = SplitByRetainBudgets(
                conversation,
                cfg,
                retainBudget,
                CheckpointHistoryBuilder.ResolveRetainTailTokenBudget(cfg, pressure, request.Force, runtimeBudget));
            if (split is null && isManualCompact)
            {
                split = CheckpointHistoryBuilder.SummarizeAll(conversation);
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
            if (OnlyReplacesCheckpoints(split))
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
                var projected = ProjectUtilizationAfter(split, handoffMessage, runtimeBudget, cfg, multiplier);
                if (projected >= cfg.DynamicCompaction.TargetUtilization)
                {
                    var tighterRetainBudget = CheckpointHistoryBuilder.ResolveRetainUserTokenBudget(
                        cfg, ContextPressureLevel.Overflow, force: true, runtimeBudget);
                    var tighter = SplitByRetainBudgets(
                        conversation,
                        cfg,
                        tighterRetainBudget,
                        CheckpointHistoryBuilder.ResolveRetainTailTokenBudget(
                            cfg, ContextPressureLevel.Overflow, force: true, runtimeBudget));
                    var tighterProjected = tighter is null || OnlyReplacesCheckpoints(tighter)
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
                            projectedAfter: (int)(Math.Min(projected, tighterProjected) * runtimeBudget.UsablePromptWindow),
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
        var compactMessages = new List<ChatMessage>();
        var utilization = request.RuntimeContext?.Budget.TotalUtilization;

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
            compactMessages.Add(CompactionMessageContent.CreateCompactionMessage(auditContent));
        }

        compactMessages.Add(summaryMessage);
        if (handoffMessage is not null)
        {
            compactMessages.Add(handoffMessage);
        }

        compactMessages.AddRange(retainedTail);
        var tokensAfterPreview = EstimateCompactedTokens(summaryMessage, retainedTail, cfg, handoffMessage);

        await storage.SaveContextSummaryAsync(
            new ContextSummary(
                IdGen.NewId(),
                session.Id,
                summary,
                originalCount,
                DateTimeOffset.UtcNow),
            cancellationToken);

        session = session.WithMessages(compactMessages);
        sessionUsageAccumulator.RecordCompaction(session.Id, tokensBefore, tokensAfterPreview);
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
    /// Static cutoff: keep the last <see cref="ContextCompactionSettings.KeepMessages"/> messages,
    /// walked back so a tool pair is not split. That puts the user turn before an open tool
    /// group into the summarized prefix.
    /// </summary>
    private static CheckpointHistoryBuilder.CheckpointSplit? SplitByLegacyKeepMessages(
        IReadOnlyList<ChatMessage> conversation,
        int estimatedTokens,
        ContextCompactionSettings cfg)
    {
        var cutoff = ConversationCutoffPlanner.DetermineCutoffIndex(conversation, estimatedTokens, cfg);
        if (cutoff <= 0 || cutoff >= conversation.Count)
        {
            return null;
        }

        return new CheckpointHistoryBuilder.CheckpointSplit(
            conversation.Take(cutoff).ToList(),
            Array.Empty<ChatMessage>(),
            conversation.Skip(cutoff).ToList(),
            cutoff);
    }

    private static CheckpointHistoryBuilder.CheckpointSplit? SplitByRetainBudgets(
        IReadOnlyList<ChatMessage> conversation,
        ContextCompactionSettings cfg,
        int retainUserTokenBudget,
        int retainTailTokenBudget) =>
        CheckpointHistoryBuilder.TrySplit(
            conversation,
            retainUserTokenBudget,
            cfg.KeepMessages > 0 ? cfg.KeepMessages : int.MaxValue,
            retainTailTokenBudget,
            cfg.RequestHistoryHygiene);

    /// <summary>True when every message the summary would replace is itself an earlier checkpoint.</summary>
    private static bool OnlyReplacesCheckpoints(CheckpointHistoryBuilder.CheckpointSplit split)
    {
        var kept = split.RetainedUsers.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        return split.PrefixToSummarize
            .Where(m => !kept.Contains(m.Id))
            .All(m => SummaryMessageBuilder.IsSummaryMessage(m) || SessionHandoffNote.IsHandoffMessage(m));
    }

    /// <summary>
    /// Utilization the compacted history would have on the estimate path (the stored measurement is
    /// dropped after a compaction), counting the summary at its full output budget.
    /// </summary>
    private static double ProjectUtilizationAfter(
        CheckpointHistoryBuilder.CheckpointSplit split,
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

    private async Task<ConversationCompactResult> ApplyMiddleCutCompactAsync(
        AgentSession session,
        CompactionExecutionRequest request,
        CancellationToken cancellationToken)
    {
        var cfg = settings.ContextCompaction;
        var conversation = ConversationMessageFilters.WithoutCompactionAudits(session.Messages);
        if (conversation.Count == 0)
        {
            return new ConversationCompactResult(session, false);
        }

        var keepHead = Math.Max(1, cfg.MiddleCutKeepHeadMessages);
        var keepTail = Math.Max(1, cfg.MiddleCutKeepTailMessages);
        if (conversation.Count <= keepHead + keepTail + 1)
        {
            return new ConversationCompactResult(session, false);
        }

        keepHead = ConversationCutoffPlanner.FindNextBalancedPrefixEnd(conversation, keepHead);
        if (keepHead >= conversation.Count)
        {
            return new ConversationCompactResult(session, false);
        }

        var tailStart = conversation.Count - keepTail;
        while (tailStart < conversation.Count && conversation[tailStart].Role == MessageRole.Tool)
        {
            tailStart++;
        }

        if (tailStart >= conversation.Count || tailStart <= keepHead)
        {
            return new ConversationCompactResult(session, false);
        }

        var middleCount = tailStart - keepHead;
        if (middleCount <= 0)
        {
            return new ConversationCompactResult(session, false);
        }

        var head = conversation.Take(keepHead).ToList();
        var middle = conversation.Skip(keepHead).Take(middleCount).ToList();
        var tail = conversation.Skip(tailStart).ToList();
        var summary = TemplateSummaryBuilder.Build(middle, cfg, mustPreserveAppendix: null);
        if (string.IsNullOrWhiteSpace(summary))
        {
            return new ConversationCompactResult(session, false);
        }

        var hiddenSummary = SummaryMessageBuilder.CreateSummaryPlaceholder(summary, transcriptPath: null, hiddenFromTimeline: true);
        var compactMessages = new List<ChatMessage>(head.Count + tail.Count + 2);
        compactMessages.AddRange(head);
        compactMessages.Add(hiddenSummary);
        compactMessages.AddRange(tail);
        var tokensBefore = ContextTokenEstimator.Estimate(
            conversation,
            cfg.IncludeReasoningInModelContext,
            hygiene: cfg.RequestHistoryHygiene);

        if (request.EmitAudit)
        {
            var auditContent = CompactionMessageContent.CreateConversationCompact(
                tokensBefore: tokensBefore,
                tokensAfter: ContextTokenEstimator.Estimate(
                    compactMessages,
                    cfg.IncludeReasoningInModelContext,
                    hygiene: cfg.RequestHistoryHygiene),
                originalMessageCount: conversation.Count,
                transcriptPath: null,
                summaryPreview: "Middle-cut compaction applied due to overflow retry skip.",
                strategy: CompactionStrategy.MiddleCutOnRetrySkipped,
                layers: [CompactionLayer.ConversationCompact],
                pressureLevel: request.Plan?.Pressure,
                utilization: request.RuntimeContext?.Budget.TotalUtilization);
            compactMessages.Insert(0, CompactionMessageContent.CreateCompactionMessage(auditContent));
        }

        session = session.WithMessages(compactMessages);
        var runContext = _runContextAccessor?.Current;
        if (_runtimeDiagnosticEventSink is { } runtimeSink)
        {
            var evt = new RuntimeDiagnosticEvent(
                eventId: "",
                ts: default,
                sequence: 0,
                sessionId: session.Id,
                runId: runContext?.RunId ?? session.Id,
                turnId: null,
                attemptId: IdGen.NewId(),
                parentAttemptId: null,
                toolCallId: null,
                messageId: null,
                component: RuntimeDiagnosticComponent.Compaction,
                phase: RuntimeDiagnosticPhase.Compact,
                eventType: "compaction.middle_cut_applied",
                severity: RuntimeDiagnosticSeverity.Warning,
                errorCode: RuntimeDiagnosticErrorCodes.CompactionMiddleCutApplied,
                message: $"keptHead={keepHead}, keptTail={keepTail}, droppedMiddle={middleCount}, summaryChars={summary.Length}");
            await runtimeSink.EnqueueAsync(evt, CancellationToken.None).ConfigureAwait(false);
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return new ConversationCompactResult(session, true);
    }
}
