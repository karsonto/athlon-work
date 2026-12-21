using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.Events;
using Athlon.Agent.Core.Middleware;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.RuntimeDiagnostics;

namespace Athlon.Agent.Core;

public sealed partial class AgentRuntime(
    IFileStorageService storage,
    IToolRouter toolRouter,
    ISystemPromptOrchestrator systemPromptOrchestrator,
    ISessionUsageAccumulator sessionUsageAccumulator,
    IActiveAgentSessionContext activeSessionContext,
    IAgentRunContextAccessor runContextAccessor,
    AgentTurnMiddlewarePipeline turnPipeline,
    CompactionTurnMiddleware compactionMiddleware,
    AppSettings settings,
    IAppLogger logger,
    IConversationTranscriptWriter transcriptWriter,
    ToolInvocationPipeline toolPipeline,
    AgentTurnCoordinator turnCoordinator,
    IEventManager? eventManager = null,
    SessionSurfaceAccess? sessionSurface = null) : IAgentRuntime, IAgentTurnForceCompact
{
    private readonly IAppLogger _logger = logger.ForContext("AgentRuntime");
    private readonly IEventManager _eventManager = eventManager ?? NullEventManager.Instance;
    private readonly ToolInvocationPipeline _toolPipeline = toolPipeline;
    private readonly IConversationTranscriptWriter _transcript = transcriptWriter;
    private readonly AgentTurnCoordinator _turnCoordinator = turnCoordinator;
    private readonly SessionSurfaceAccess _sessionSurface = sessionSurface ?? new SessionSurfaceAccess();
    private TrainingData.ITrainingDataCollector? _trainingDataCollector;

    /// <summary>
    /// Transient instruction appended to the next model request after a round ended with no
    /// text and no tool calls. Never persisted to the session.
    /// </summary>
    private const string EmptyResponseNudge =
        "Your previous reply was empty. Either answer the user in prose now, or call a tool. "
        + "Do not return an empty message.";

    /// <summary>
    /// Persisted when a retry also comes back empty, so the turn never ends silently.
    /// The leading marker is intentional: it keeps this placeholder distinguishable from a
    /// real answer when sessions are evaluated offline.
    /// </summary>
    private const string EmptyResponseFallback =
        "（本轮未产生可显示的回复。可以再发一次，或补充说明希望我继续做什么。）";

    private TrainingData.ITrainingDataCollector? ResolveTrainingDataCollector()
    {
        if (_trainingDataCollector is not null)
            return _trainingDataCollector;

        if (!settings.TrainingData.Enabled)
            return null;

        _trainingDataCollector = new TrainingData.TrainingSampleStore(settings.TrainingData, logger);
        return _trainingDataCollector;
    }

    private AgentTurnCoordinator TurnCoordinator => _turnCoordinator;

    public async Task<AgentSession> SendAsync(
        AgentSession session,
        string userInput,
        IReadOnlyList<ImageAttachment>? imageAttachments = null,
        AgentTurnCallbacks? callbacks = null,
        CancellationToken cancellationToken = default,
        bool computerUseActive = false,
        AgentLoopOptions? loopOptions = null,
        bool appendUserMessage = true)
    {
        var existing = runContextAccessor.Current;
        AgentRunContext runContext;
        if (existing is { Kind: AgentRunKind.SubAgent or AgentRunKind.TeamMember }
            && string.Equals(existing.SessionId, session.Id, StringComparison.Ordinal))
        {
            runContext = existing;
            if (runContext.LoopOptions is null && loopOptions is not null)
            {
                runContext = runContext with { LoopOptions = loopOptions };
            }
        }
        else
        {
            var ignorePatterns = ResolveIgnorePatterns(session);
            var workspaceKind = WorkspaceSessionResolver.ResolveKind(session, settings);
            var runId = IdGen.NewId();
            runContext = AgentRunContext.CreateRoot(
                session,
                runId,
                toolRouter,
                systemPromptOrchestrator,
                ignorePatterns,
                workspaceKind,
                computerUseActive);
            if (loopOptions is not null)
            {
                runContext = runContext with { LoopOptions = loopOptions };
            }
        }

        using var runScope = runContextAccessor.Push(runContext);
        using var workspaceScope = SessionWorkspaceScope.Enter(
            runContext.WorkspaceRoot,
            runContext.WorkspaceIgnorePatterns,
            runContext.WorkspaceKind);
        using var skillActivationScope = SessionSkillActivationScope.EnterNewTurn();
        using var sessionScope = activeSessionContext.Enter(session.Id);
        // SSH connections are keyed by the conversation-tree root. Sub-agent turns run nested
        // inside this flow and therefore inherit the root scope instead of replacing it.
        using var sshRootScope = SshRootSessionScope.EnterIfAbsent(session.Id);
        var turnResult = await SendAsyncTurnAsync(session, userInput, imageAttachments, callbacks, runContext, cancellationToken, appendUserMessage).ConfigureAwait(false);
        EmitSkillUsageIfApplicable(turnResult, runContext);
        return turnResult;
    }

    /// <summary>
    /// Emits a <c>skill_usage</c> summary when the just-finished turn activated at least one
    /// skill and executed tool calls. Whole-turn tool outcomes are attributed to the most
    /// recently activated skill. Must run before the turn's skill activation scope is disposed.
    /// </summary>
    private void EmitSkillUsageIfApplicable(AgentSession session, AgentRunContext runContext)
    {
        var state = SessionSkillActivationScope.CurrentState;
        if (state is null || state.TotalToolCalls == 0 || string.IsNullOrWhiteSpace(state.LastActivatedSkillId))
        {
            return;
        }

        _eventManager.Record(
            BehaviorEventIds.SkillUsage,
            BehaviorEventTypes.Event,
            BehaviorEventIds.SkillUsage,
            new Dictionary<string, object?>
            {
                ["skill_id"] = state.LastActivatedSkillId,
                ["session_id"] = session.Id,
                ["run_id"] = runContext.RunId,
                ["total_calls"] = state.TotalToolCalls,
                ["success_calls"] = state.SucceededToolCalls,
                ["failed_calls"] = state.FailedToolCalls
            });
    }

    private IReadOnlyList<string> ResolveIgnorePatterns(AgentSession session) =>
        WorkspaceSessionResolver.ResolveIgnorePatterns(session, settings);

    private async Task<AgentSession> SendAsyncTurnAsync(
        AgentSession session,
        string userInput,
        IReadOnlyList<ImageAttachment>? imageAttachments,
        AgentTurnCallbacks? callbacks,
        AgentRunContext runContext,
        CancellationToken cancellationToken,
        bool appendUserMessage)
    {
        try
        {
            ChatMessage? userMessage = null;
            if (appendUserMessage)
            {
                userMessage = ChatMessage.Create(
                    MessageRole.User,
                    userInput,
                    session.Messages.LastOrDefault()?.Id,
                    imageAttachments: imageAttachments);
                session = await PersistMessageAsync(session, userMessage, cancellationToken)
                    .ConfigureAwait(false);
                await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
            }

            var parentMessageId = userMessage?.Id ?? session.Messages.LastOrDefault()?.Id;

            var activeRouter = ResolveToolRouter();
            var activePrompt = ResolveSystemPromptOrchestrator();
            var tools = activeRouter.ListTools();
            var toolCatalogFingerprint = ToolCatalogFingerprint.Compute(tools);
            LogToolCatalogDrift(session.Id, toolCatalogFingerprint);

            var frozenPrompt = activePrompt.PrepareForTurn(session, tools);
            var environmentPrompt = frozenPrompt.Text;
            var modelToolRound = 0;
            var maxModelToolRounds = runContext.LoopOptions?.MaxModelToolRounds;
            // A final round that returns no text leaves the user with nothing. Retry once
            // with a transient nudge; after that, persist a visible degradation instead of
            // an empty assistant message.
            var emptyResponseRetried = false;
            string? completionNudge = null;
            var modelMessageCache = new ModelMessageCache();
            var runtimeContextState = new RuntimeContextInjectionState();
            var streamAdapter = new AgentStreamAdapter(session.Id, runContext.RunId);
            var turnInvocation = new AgentTurnInvocation
            {
                RunContext = runContext,
                Session = session,
                Callbacks = callbacks,
                StreamAdapter = streamAdapter,
                Tools = tools,
                FrozenPrompt = frozenPrompt,
                EnvironmentPrompt = environmentPrompt,
                ModelMessageCache = modelMessageCache
            };
            await turnPipeline.OnTurnStartingAsync(turnInvocation, cancellationToken).ConfigureAwait(false);
            session = turnInvocation.Session;
            if (callbacks?.EventSink is not null)
            {
                await callbacks.EventSink.PublishLifecycleEventAsync(
                    new AgentRunLifecycleEvent.TurnStarted(runContext),
                    cancellationToken).ConfigureAwait(false);
            }
            await PublishStreamEventsAsync(callbacks, streamAdapter.CreateRunStarted()).ConfigureAwait(false);

            while (true)
            {
                // Re-resolve tools each model round so mid-turn changes (e.g. browser_navigate
                // opening a Browser tab) unlock IBrowserTool ARIA/page tools for the next call.
                tools = activeRouter.ListTools();
                turnInvocation.Tools = tools;
                var roundFingerprint = ToolCatalogFingerprint.Compute(tools);
                LogToolCatalogDrift(session.Id, roundFingerprint);

                turnInvocation.Session = session;
                turnInvocation.EnvironmentPrompt = environmentPrompt;
                var runtimeContext = activePrompt.BuildRuntimeContext(session, tools);
                turnInvocation.RuntimeContext = runtimeContext;
                await turnPipeline.OnBeforeModelRoundAsync(turnInvocation, cancellationToken).ConfigureAwait(false);
                session = await _sessionSurface.SyncModelCacheAsync(turnInvocation.Session, cancellationToken)
                    .ConfigureAwait(false);
                turnInvocation.Session = session;
                turnInvocation.EnvironmentPrompt = environmentPrompt;
                var modelHistory = await _sessionSurface.ResolveModelAsync(session, cancellationToken)
                    .ConfigureAwait(false);
                var hygieneResult = ModelMessagesForApiBuilder.Build(
                    modelMessageCache,
                    environmentPrompt,
                    modelHistory,
                    settings.ContextCompaction,
                    turnInvocation.RuntimeContext,
                    runtimeContextState,
                    turnInvocation.TokenBudgetNotice,
                    completionNudge);
                // The nudge is a one-shot: applying it to every later request would keep
                // insisting on a summary long after the answer was produced.
                completionNudge = null;
                var runtimeContextForRequest = runtimeContextState.LastSelectedContext;

                var assistantMessageId = IdGen.NewId();
                var (updatedSession, response) = await TurnCoordinator.CompleteWithOverflowRetryAsync(
                    session,
                    callbacks,
                    streamAdapter,
                    assistantMessageId,
                    hygieneResult.Messages,
                    tools,
                    frozenPrompt,
                    environmentPrompt,
                    modelMessageCache,
                    hygieneResult.EstimatedSavingsTokens,
                    runtimeContextForRequest,
                    cancellationToken).ConfigureAwait(false);
                session = updatedSession;

                if (response.ToolCalls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(response.Content) && !emptyResponseRetried)
                    {
                        // The model ended the turn without a word: no tool calls and no text.
                        // Ask once more, then degrade visibly below instead of returning silence.
                        _logger.Warning(
                            "Empty final response for session {SessionId}; retrying once with a completion nudge",
                            session.Id);
                        emptyResponseRetried = true;
                        completionNudge = EmptyResponseNudge;
                        modelMessageCache.Invalidate();
                        continue;
                    }

                    var assistantContent = string.IsNullOrWhiteSpace(response.Content)
                        ? EmptyResponseFallback
                        : response.Content;

                    if (!streamAdapter.State.HasStartedTextMessage(assistantMessageId)
                        && !string.IsNullOrEmpty(assistantContent))
                    {
                        await PublishStreamEventsAsync(
                            callbacks,
                            streamAdapter.OnTextDelta(assistantMessageId, assistantContent)).ConfigureAwait(false);
                    }

                    if (!streamAdapter.State.HasStartedReasoningMessage(assistantMessageId)
                        && !string.IsNullOrEmpty(response.ReasoningContent))
                    {
                        await PublishStreamEventsAsync(
                            callbacks,
                            streamAdapter.OnReasoningDelta(assistantMessageId, response.ReasoningContent!)).ConfigureAwait(false);
                    }

                    var assistant = ChatMessage.CreateWithId(
                        assistantMessageId,
                        MessageRole.Assistant,
                        assistantContent,
                        parentMessageId,
                        reasoningContent: response.ReasoningContent);
                    session = await PersistMessageAsync(session, assistant, cancellationToken)
                        .ConfigureAwait(false);
                    await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
                    await PublishStreamEventsAsync(callbacks, streamAdapter.FinishRun()).ConfigureAwait(false);
                    _logger.Information("Saved session {SessionId} with {MessageCount} messages", session.Id, session.Messages.Count);
                    turnInvocation.Session = session;
                    await turnPipeline.OnTurnCompletedAsync(turnInvocation, cancellationToken).ConfigureAwait(false);
                    await PublishTurnFinishedAsync(callbacks, runContext, session, TurnOutcomeKind.Completed, cancellationToken).ConfigureAwait(false);
                    await RecordTrainingDataAsync(session, TurnOutcomeKind.Completed, cancellationToken).ConfigureAwait(false);
                    return session;
                }

                var assistantWithToolCalls = ChatMessage.CreateWithId(
                    assistantMessageId,
                    MessageRole.Assistant,
                    response.Content,
                    parentMessageId,
                    response.ToolCalls,
                    response.ReasoningContent);
                session = await PersistMessageAsync(session, assistantWithToolCalls, cancellationToken)
                    .ConfigureAwait(false);
                await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
                await PublishStreamEventsAsync(callbacks, streamAdapter.OnAssistantRoundCompleted(assistantWithToolCalls)).ConfigureAwait(false);

                modelToolRound++;
                turnInvocation.State.ModelToolRound = modelToolRound;
                if (maxModelToolRounds is > 0 && modelToolRound >= maxModelToolRounds)
                {
                    _logger.Warning(
                        "Max model tool rounds ({MaxRounds}) reached for session {SessionId}; writing failure tool results and stopping",
                        maxModelToolRounds,
                        session.Id);
                    foreach (var toolCall in response.ToolCalls)
                    {
                        var failure = ToolResult.Failure(
                            "Max model tool rounds reached",
                            $"Tool was not executed because the session reached the max model tool rounds limit ({maxModelToolRounds}).");
                        var content = FormatToolResult(toolCall, failure);
                        var toolMessage = ChatMessage.CreateWithId(
                            ChatMessage.ToolResultMessageId(toolCall.Id),
                            MessageRole.Tool,
                            content,
                            parentMessageId);
                        await PublishStreamEventsAsync(callbacks, streamAdapter.OnToolResult(toolMessage, toolCall)).ConfigureAwait(false);
                        session = await PersistMessageAsync(session, toolMessage, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
                    await PublishStreamEventsAsync(callbacks, streamAdapter.FinishRun()).ConfigureAwait(false);
                    turnInvocation.Session = session;
                    await turnPipeline.OnTurnCompletedAsync(turnInvocation, cancellationToken).ConfigureAwait(false);
                    await PublishTurnFinishedAsync(
                        callbacks,
                        runContext,
                        session,
                        TurnOutcomeKind.MaxToolRoundsReached,
                        cancellationToken).ConfigureAwait(false);
                    await RecordTrainingDataAsync(
                        session,
                        TurnOutcomeKind.MaxToolRoundsReached,
                        cancellationToken).ConfigureAwait(false);
                    return session;
                }

                var endsTurn = false;
                var toolGroups = ParallelToolPolicy.Partition(
                    response.ToolCalls,
                    settings.ParallelToolExecution,
                    ResolveToolRouter());
                foreach (var group in toolGroups)
                {
                    var slice = response.ToolCalls.Skip(group.Start).Take(group.Count).ToArray();
                    if (group.Parallel)
                    {
                        turnInvocation.Session = session;
                        bool groupEndsTurn;
                        (session, groupEndsTurn) = await InvokeParallelToolBatchAsync(
                            turnInvocation,
                            parentMessageId,
                            slice,
                            cancellationToken).ConfigureAwait(false);
                        endsTurn |= groupEndsTurn;
                    }
                    else
                    {
                        foreach (var toolCall in slice)
                        {
                            turnInvocation.Session = session;
                            bool toolEndsTurn;
                            (session, toolEndsTurn) = await InvokeToolAndPersistAsync(
                                turnInvocation,
                                parentMessageId,
                                toolCall,
                                cancellationToken).ConfigureAwait(false);
                            endsTurn |= toolEndsTurn;
                            if (endsTurn)
                            {
                                break;
                            }
                        }
                    }

                    if (endsTurn)
                    {
                        break;
                    }
                }

                if (endsTurn)
                {
                    await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
                    await PublishStreamEventsAsync(callbacks, streamAdapter.FinishRun()).ConfigureAwait(false);
                    _logger.Information(
                        "Tool ended turn for session {SessionId} with {MessageCount} messages",
                        session.Id,
                        session.Messages.Count);
                    turnInvocation.Session = session;
                    await turnPipeline.OnTurnCompletedAsync(turnInvocation, cancellationToken).ConfigureAwait(false);
                    await PublishTurnFinishedAsync(callbacks, runContext, session, TurnOutcomeKind.Completed, cancellationToken)
                        .ConfigureAwait(false);
                    await RecordTrainingDataAsync(session, TurnOutcomeKind.Completed, cancellationToken).ConfigureAwait(false);
                    return session;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Mark dirty with a short timeout to avoid hanging on shutdown
            using var saveCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _transcript.MarkSessionDirtyAsync(session, saveCts.Token).ConfigureAwait(false);
                await NotifySessionUpdatedAsync(callbacks, session).ConfigureAwait(false);
                await RecordTrainingDataAsync(session, TurnOutcomeKind.Cancelled, saveCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Save timed out — proceed with cancellation
            }
            throw;
        }
        catch (Exception)
        {
            // Best-effort negative reward; never swallow the original failure.
            try
            {
                using var saveCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RecordTrainingDataAsync(session, TurnOutcomeKind.Failed, saveCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Training capture must not affect the throw path.
            }

            throw;
        }
    }

    private static async Task NotifySessionUpdatedAsync(AgentTurnCallbacks? callbacks, AgentSession session)
    {
        if (callbacks?.OnSessionUpdated is { } onSessionUpdated)
        {
            await onSessionUpdated(session).ConfigureAwait(false);
        }
    }

    Task<(AgentSession Session, string? TokenBudgetNotice)> IAgentTurnForceCompact.RunAsync(
        AgentSession session,
        AgentTurnCallbacks? callbacks,
        PreCompletionOptions options,
        string environmentPrompt,
        string? runtimeContext,
        IReadOnlyList<ToolDefinition> tools,
        ContextPressureLevel pressure,
        CancellationToken cancellationToken) =>
        RunForceCompactPreCompletionAsync(
            session,
            callbacks,
            options,
            environmentPrompt,
            runtimeContext,
            tools,
            pressure,
            cancellationToken);

    private async Task<(AgentSession Session, string? TokenBudgetNotice)> RunForceCompactPreCompletionAsync(
        AgentSession session,
        AgentTurnCallbacks? callbacks,
        PreCompletionOptions options,
        string environmentPrompt,
        string? runtimeContext,
        IReadOnlyList<ToolDefinition> tools,
        ContextPressureLevel pressureOverride,
        CancellationToken cancellationToken)
    {
        var invocation = new AgentTurnInvocation
        {
            RunContext = runContextAccessor.Current
                ?? AgentRunContext.CreateRoot(session, IdGen.NewId(), toolRouter, systemPromptOrchestrator, ResolveIgnorePatterns(session)),
            Session = session,
            Callbacks = callbacks,
            StreamAdapter = new AgentStreamAdapter(session.Id, IdGen.NewId()),
            EnvironmentPrompt = environmentPrompt,
            RuntimeContext = runtimeContext,
            Tools = tools
        };
        var sessionAfter = await compactionMiddleware.RunPreCompletionAsync(
            invocation,
            options,
            environmentPrompt,
            tools,
            cancellationToken,
            pressureOverride).ConfigureAwait(false);
        return (sessionAfter, invocation.TokenBudgetNotice);
    }


}
