using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.RuntimeDiagnostics;

namespace Athlon.Agent.Core;

public sealed class AgentTurnCoordinator(
    IAgentModelClient modelClient,
    ITokenEstimatorCalibrator tokenEstimatorCalibrator,
    ISessionUsageAccumulator sessionUsageAccumulator,
    IPromptPressureStore promptPressureStore,
    IFileStorageService storage,
    AppSettings settings,
    IAgentRunContextAccessor runContextAccessor,
    IAgentTurnForceCompact forceCompact,
    IAppLogger logger,
    IEventManager? eventManager = null,
    IRuntimeDiagnosticEventSink runtimeDiagnosticEventSink = null!)
{
    private readonly IAppLogger _logger = logger.ForContext("AgentTurnCoordinator");
    private readonly IEventManager _eventManager = eventManager ?? NullEventManager.Instance;
    private readonly IRuntimeDiagnosticEventSink _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;
    private static readonly ConditionalWeakTable<AgentRunContext, StrongBox<int>> MiddleCutAttemptsByRun = new();

    public async Task<(AgentSession Session, AgentModelResponse Response)> CompleteWithOverflowRetryAsync(
        AgentSession session,
        AgentTurnCallbacks? callbacks,
        AgentStreamAdapter streamAdapter,
        string assistantMessageId,
        IReadOnlyList<AgentModelMessage> modelMessages,
        IReadOnlyList<ToolDefinition> tools,
        FrozenSystemPrompt frozenPrompt,
        string environmentPrompt,
        ModelMessageCache? modelMessageCache,
        int contextSavingsTokens,
        string? runtimeContext,
        CancellationToken cancellationToken)
    {
        var initialAttemptId = IdGen.NewId();
        try
        {
            var allowToolCalls = ScheduleTurnScope.Current?.AllowToolCalls ?? true;
            var request = new AgentModelRequest(modelMessages, tools, AllowToolCalls: allowToolCalls);
            var response = await CompleteRecordedAsync(
                session, callbacks, streamAdapter, assistantMessageId, request, environmentPrompt,
                runtimeContext, contextSavingsTokens, initialAttemptId, null, cancellationToken).ConfigureAwait(false);
            return (session, response);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not HttpStatusCode.Forbidden && AgentRuntime.IsContextLengthError(ex))
        {
            var failedTokens = RequestHistoryHygiene.EstimatePayloadTokens(modelMessages);
            _logger.Warning("Context length exceeded for session {SessionId}; forcing compact before retry", session.Id);

            await EmitContextLengthExceededDiagnosticAsync(session, initialAttemptId, ex).ConfigureAwait(false);

            RecordOverflowRetryEvent(session, failedTokens);

            var compacted = await forceCompact.RunAsync(
                session,
                callbacks,
                PreCompletionOptions.ForceCompact,
                environmentPrompt,
                runtimeContext,
                tools,
                ContextPressureLevel.Overflow,
                cancellationToken).ConfigureAwait(false);
            session = compacted.Session;

            modelMessageCache?.Invalidate();
            var retryResult = ModelMessagesForApiBuilder.Build(
                modelMessageCache,
                frozenPrompt.Text,
                session.Messages,
                settings.ContextCompaction,
                runtimeContext,
                tokenBudgetNotice: compacted.TokenBudgetNotice);
            var retryTokens = RequestHistoryHygiene.EstimatePayloadTokens(retryResult.Messages);
            var allowToolCalls = ScheduleTurnScope.Current?.AllowToolCalls ?? true;
            if (retryTokens >= failedTokens)
            {
                await HandleOverflowRetrySkippedAsync(callbacks, session, initialAttemptId, tools, environmentPrompt, runtimeContext, failedTokens, retryTokens).ConfigureAwait(false);
                if (!settings.ContextCompaction.MiddleCutOnRetrySkipped)
                {
                    throw;
                }

                if (runContextAccessor.Current is { } runContext)
                {
                    var attempts = MiddleCutAttemptsByRun.GetOrCreateValue(runContext);
                    if (attempts.Value >= Math.Max(1, settings.ContextCompaction.MiddleCutMaxPerRun))
                    {
                        throw;
                    }

                    attempts.Value++;
                }

                var middleCut = await forceCompact.RunAsync(
                    session,
                    callbacks,
                    new PreCompletionOptions
                    {
                        AllowTruncateArgs = true,
                        AllowConversationCompact = true,
                        ForceConversationCompact = true,
                        EmitCompactionAudit = true,
                        Strategy = CompactionStrategy.MiddleCutOnRetrySkipped
                    },
                    environmentPrompt,
                    runtimeContext,
                    tools,
                    ContextPressureLevel.Overflow,
                    cancellationToken).ConfigureAwait(false);
                session = middleCut.Session;

                modelMessageCache?.Invalidate();
                var middleCutResult = ModelMessagesForApiBuilder.Build(
                    modelMessageCache,
                    frozenPrompt.Text,
                    session.Messages,
                    settings.ContextCompaction,
                    runtimeContext,
                    tokenBudgetNotice: middleCut.TokenBudgetNotice);
                var middleRetryTokens = RequestHistoryHygiene.EstimatePayloadTokens(middleCutResult.Messages);
                if (middleRetryTokens >= failedTokens)
                {
                    throw;
                }

                var middleCutRequest = new AgentModelRequest(middleCutResult.Messages, tools, AllowToolCalls: allowToolCalls);
                var middleCutResponse = await CompleteRecordedAsync(
                    session,
                    callbacks,
                    streamAdapter,
                    assistantMessageId,
                    middleCutRequest,
                    environmentPrompt,
                    runtimeContext,
                    middleCutResult.EstimatedSavingsTokens,
                    IdGen.NewId(),
                    ParentAttemptId: initialAttemptId,
                    cancellationToken).ConfigureAwait(false);
                return (session, middleCutResponse);
            }

            var request = new AgentModelRequest(retryResult.Messages, tools, AllowToolCalls: allowToolCalls);
            var response = await CompleteRecordedAsync(
                session, callbacks, streamAdapter, assistantMessageId, request, environmentPrompt,
                runtimeContext, retryResult.EstimatedSavingsTokens, IdGen.NewId(),
                ParentAttemptId: initialAttemptId, cancellationToken).ConfigureAwait(false);
            return (session, response);
        }
    }

    private async Task HandleOverflowRetrySkippedAsync(
        AgentTurnCallbacks? callbacks,
        AgentSession session,
        string attemptId,
        IReadOnlyList<ToolDefinition> tools,
        string environmentPrompt,
        string? runtimeContext,
        int failedTokens,
        int retryTokens)
    {
        _logger.Warning(
            "Overflow checkpoint did not reduce payload for session {SessionId} (failed={FailedTokens}, retry={RetryTokens}); skipping retry",
            session.Id,
            failedTokens,
            retryTokens);
        CompactionDecisionLog.Write(
            _logger,
            _runtimeDiagnosticEventSink,
            session.Id,
            outcome: "skipped",
            reason: "payload_not_reduced",
            pressure: ContextPressureLevel.Overflow,
            tokensBefore: failedTokens,
            projectedAfter: retryTokens);
        _eventManager.Record(
            BehaviorEventIds.Context,
            BehaviorEventTypes.Event,
            BehaviorEventIds.Context,
            new Dictionary<string, object?>
            {
                ["action"] = "overflow_retry_skipped",
                ["reason"] = "payload_not_reduced",
                ["session_id"] = session.Id,
                ["failed_tokens"] = failedTokens,
                ["retry_tokens"] = retryTokens
            });
        var skipMultiplier = tokenEstimatorCalibrator.GetMultiplier(session.Id);
        var skipBudget = ContextBudgetCalculator.Compute(
            environmentPrompt,
            tools,
            session.Messages,
            settings.ContextCompaction,
            settings.Model,
            skipMultiplier,
            runtimeContext);
        await AgentRuntime.PublishStreamEventsAsync(
            callbacks,
            [
                new AgentStreamEvent.OverflowRetrySkipped(failedTokens, retryTokens, "payload_not_reduced"),
                new AgentStreamEvent.ContextBudgetUpdated(skipBudget, ContextPressureLevel.Overflow)
            ]).ConfigureAwait(false);
        var skipContext = runContextAccessor.Current;
        var skipEvt = new RuntimeDiagnosticEvent(
            eventId: "",
            ts: default,
            sequence: 0,
            sessionId: session.Id,
            runId: skipContext?.RunId ?? session.Id,
            turnId: null,
            attemptId: attemptId,
            parentAttemptId: null,
            toolCallId: null,
            messageId: null,
            component: RuntimeDiagnosticComponent.Compaction,
            phase: RuntimeDiagnosticPhase.Persist,
            eventType: "compaction.retry_skipped",
            severity: RuntimeDiagnosticSeverity.Warning,
            errorCode: RuntimeDiagnosticErrorCodes.CompactionRetrySkipped,
            message: $"Retry skipped because checkpointed payload was not reduced (failed={failedTokens}, retry={retryTokens}).");
        await _runtimeDiagnosticEventSink.EnqueueAsync(skipEvt, CancellationToken.None).ConfigureAwait(false);
    }

    private void RecordOverflowRetryEvent(AgentSession session, int failedTokens)
    {
        _eventManager.Record(
            BehaviorEventIds.Context,
            BehaviorEventTypes.Event,
            BehaviorEventIds.Context,
            new Dictionary<string, object?>
            {
                ["action"] = "overflow_retry",
                ["session_id"] = session.Id,
                ["failed_tokens"] = failedTokens
            });
    }

    private async Task EmitContextLengthExceededDiagnosticAsync(AgentSession session, string attemptId, HttpRequestException ex)
    {
        // Contract: 关键故障同时写结构化诊断事件，便于 diagnose_logs 回放归因。
        var context = runContextAccessor.Current;
        var evt = new RuntimeDiagnosticEvent(
            eventId: "",
            ts: default,
            sequence: 0,
            sessionId: session.Id,
            runId: context?.RunId ?? session.Id,
            turnId: null,
            attemptId: attemptId,
            parentAttemptId: null,
            toolCallId: null,
            messageId: null,
            component: RuntimeDiagnosticComponent.Model,
            phase: RuntimeDiagnosticPhase.Request,
            eventType: "model.context_length_exceeded",
            severity: RuntimeDiagnosticSeverity.Error,
            errorCode: RuntimeDiagnosticErrorCodes.ModelContextLengthExceeded,
            message: ex.Message);
        await _runtimeDiagnosticEventSink.EnqueueAsync(evt, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<AgentModelResponse> CompleteRecordedAsync(
        AgentSession session,
        AgentTurnCallbacks? callbacks,
        AgentStreamAdapter streamAdapter,
        string assistantMessageId,
        AgentModelRequest request,
        string environmentPrompt,
        string? runtimeContext,
        int contextSavingsTokens,
        string attemptId,
        string? ParentAttemptId,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var response = await modelClient.CompleteAsync(
                request,
                token => AgentRuntime.PublishStreamEventsAsync(callbacks, streamAdapter.OnTextDelta(assistantMessageId, token)),
                token => AgentRuntime.PublishStreamEventsAsync(callbacks, streamAdapter.OnReasoningDelta(assistantMessageId, token)),
                delta => AgentRuntime.PublishStreamEventsAsync(callbacks, streamAdapter.OnToolCallDelta(assistantMessageId, delta)),
                cancellationToken).ConfigureAwait(false);
            response = response with { Usage = ModelUsageAccounting.Resolve(request, response) };
            sw.Stop();
            await RecordModelUsageAsync(
                session, callbacks, environmentPrompt, runtimeContext, request.Tools, response,
                contextSavingsTokens, attemptId, ParentAttemptId, sw.ElapsedMilliseconds).ConfigureAwait(false);
            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            var context = runContextAccessor.Current;
            var purpose = context?.ParentSessionId is null ? ModelCallPurpose.Chat : ModelCallPurpose.SubAgent;
            var promptTokens = ContextTokenEstimator.EstimateModelRequest(request);
            var failedUsage = new ModelUsage(promptTokens, 0, promptTokens);
            sessionUsageAccumulator.RecordCall(session.Id, attemptId, purpose, failedUsage);
            if (context?.ParentSessionId is { } parentSessionId)
            {
                sessionUsageAccumulator.RecordCall(
                    parentSessionId, attemptId, ModelCallPurpose.SubAgent, failedUsage, subAgentRollup: true);
            }
            await storage.AppendAttemptEventAsync(
                session.Id,
                new AgentAttemptEvent(
                    DateTimeOffset.UtcNow, attemptId, session.Id, context?.RunId ?? session.Id,
                    AgentAttemptKind.Model,
                    purpose,
                    null, ToolCatalogFingerprint.Compute(request.Tools), session.ModelName,
                    promptTokens, 0, "failure",
                    ex.GetType().Name, sw.ElapsedMilliseconds, ParentAttemptId),
                CancellationToken.None).ConfigureAwait(false);

            // 跟踪模型请求失败：用于 diagnose_logs 收敛根因（默认归类为 request_failed）。
            if (ex is not HttpRequestException httpEx || !AgentRuntime.IsContextLengthError(httpEx))
            {
                var mappedCode = ResolveModelFailureCode(ex);
                var evt = new RuntimeDiagnosticEvent(
                    eventId: "",
                    ts: default,
                    sequence: 0,
                    sessionId: session.Id,
                    runId: context?.RunId ?? session.Id,
                    turnId: null,
                    attemptId: attemptId,
                    parentAttemptId: ParentAttemptId,
                    toolCallId: null,
                    messageId: null,
                    component: RuntimeDiagnosticComponent.Model,
                    phase: RuntimeDiagnosticPhase.Request,
                    eventType: "model.request_failed",
                    severity: RuntimeDiagnosticSeverity.Error,
                    errorCode: mappedCode,
                    message: ex.Message);
                await _runtimeDiagnosticEventSink.EnqueueAsync(evt, CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
    }

    private static string ResolveModelFailureCode(Exception ex)
    {
        if (ex is JsonException)
        {
            var message = ex.Message ?? string.Empty;
            if (message.Contains("tool", StringComparison.OrdinalIgnoreCase)
                && message.Contains("argument", StringComparison.OrdinalIgnoreCase))
            {
                return RuntimeDiagnosticErrorCodes.ModelToolCallJsonInvalid;
            }

            return RuntimeDiagnosticErrorCodes.ModelResponseJsonInvalid;
        }

        return RuntimeDiagnosticErrorCodes.ModelRequestFailed;
    }

    private async Task RecordModelUsageAsync(
        AgentSession session,
        AgentTurnCallbacks? callbacks,
        string environmentPrompt,
        string? runtimeContext,
        IReadOnlyList<ToolDefinition> tools,
        AgentModelResponse response,
        int contextSavingsTokens,
        string attemptId,
        string? parentAttemptId,
        long latencyMs)
    {
        if (response.Usage?.PromptTokens is not > 0)
        {
            return;
        }

        // The calibrator learns actual / raw, so the estimate must be uncalibrated and exclude the
        // safety margin, which is not part of the payload.
        var rawBudget = ContextBudgetCalculator.Compute(
            environmentPrompt,
            tools,
            session.Messages,
            settings.ContextCompaction,
            settings.Model,
            calibrationMultiplier: 1.0,
            runtimeContext);
        var rawPromptTokens = rawBudget.FixedOverhead - rawBudget.MarginTokens + rawBudget.EstimatedHistory;
        tokenEstimatorCalibrator.Observe(session.Id, rawPromptTokens, response.Usage.PromptTokens);
        promptPressureStore.Record(
            session.Id,
            response.Usage.PromptTokens.Value,
            session.Messages.Count > 0 ? session.Messages[^1].Id : null);

        var context = runContextAccessor.Current;
        var purpose = context?.ParentSessionId is null ? ModelCallPurpose.Chat : ModelCallPurpose.SubAgent;
        var snapshot = sessionUsageAccumulator.RecordCall(
            session.Id, attemptId, purpose, response.Usage, contextSavingsTokens);
        var parentSessionId = context?.ParentSessionId;
        if (parentSessionId is not null)
        {
            sessionUsageAccumulator.RecordCall(
                parentSessionId, attemptId, ModelCallPurpose.SubAgent, response.Usage,
                contextSavingsTokens, subAgentRollup: true);
            snapshot = sessionUsageAccumulator.Get(parentSessionId);
        }

        await storage.AppendAttemptEventAsync(
            session.Id,
            new AgentAttemptEvent(
                DateTimeOffset.UtcNow, attemptId, session.Id, context?.RunId ?? session.Id,
                AgentAttemptKind.Model, purpose, null, ToolCatalogFingerprint.Compute(tools),
                session.ModelName, response.Usage.PromptTokens ?? 0, response.Usage.CompletionTokens ?? 0,
                "success", null, latencyMs, parentAttemptId)).ConfigureAwait(false);

        if (callbacks?.OnUsageRecorded is { } onUsage)
        {
            await onUsage(snapshot).ConfigureAwait(false);
        }

        var events = new List<AgentStreamEvent> { new AgentStreamEvent.UsageRecorded(snapshot) };
        if (contextSavingsTokens > 0)
        {
            events.Add(new AgentStreamEvent.ContextHygieneApplied(contextSavingsTokens));
            _eventManager.Record(
                BehaviorEventIds.Context,
                BehaviorEventTypes.Event,
                BehaviorEventIds.Context,
                new Dictionary<string, object?>
                {
                    ["action"] = "hygiene",
                    ["session_id"] = session.Id,
                    ["estimated_savings_tokens"] = contextSavingsTokens
                });
        }

        await AgentRuntime.PublishStreamEventsAsync(callbacks, events).ConfigureAwait(false);
    }

}
