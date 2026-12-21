using System.IO;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Middleware;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Core.Streaming;

namespace Athlon.Agent.App.Services;

public sealed record ManualCompactionResult(
    AgentSession Session,
    bool Compacted,
    string? StatusMessage = null);

public sealed class SessionCompactionService(
    CompactionTurnMiddleware compactionMiddleware,
    IToolRouter toolRouter,
    ISystemPromptOrchestrator promptOrchestrator,
    AppSettings settings,
    ITokenEstimatorCalibrator tokenEstimatorCalibrator,
    IPromptPressureStore promptPressureStore,
    SessionSurfaceAccess? sessionSurface = null)
{
    private readonly SessionSurfaceAccess _sessionSurface = sessionSurface ?? new SessionSurfaceAccess();

    public async Task<ManualCompactionResult> CompactAsync(
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        session = await _sessionSurface.SyncModelCacheAsync(session, cancellationToken)
            .ConfigureAwait(false);
        var conversation = session.Messages
            .Where(message => message.Role != MessageRole.Compaction)
            .ToList();
        if (conversation.Count == 0)
        {
            return new ManualCompactionResult(session, false);
        }

        var messageIdsBefore = session.Messages
            .Select(message => message.Id)
            .ToHashSet(StringComparer.Ordinal);

        var tools = toolRouter.ListTools();
        var frozen = promptOrchestrator.PrepareForTurn(session, tools);
        var environmentPrompt = frozen.Text;
        var runContext = AgentRunContext.CreateRoot(
            session,
            IdGen.NewId(),
            toolRouter,
            promptOrchestrator,
            ResolveIgnorePatterns(session),
            WorkspaceSessionResolver.ResolveKind(session, settings));

        var invocation = new AgentTurnInvocation
        {
            RunContext = runContext,
            Session = session,
            StreamAdapter = new AgentStreamAdapter(session.Id, runContext.RunId),
            FrozenPrompt = frozen,
            EnvironmentPrompt = environmentPrompt,
            Tools = tools
        };

        var compactedSession = await compactionMiddleware.RunPreCompletionAsync(
            invocation,
            PreCompletionOptions.ManualCompact,
            environmentPrompt,
            tools,
            cancellationToken,
            ContextPressureLevel.Critical).ConfigureAwait(false);

        var compacted = HasCompactionStructureChange(compactedSession, messageIdsBefore);
        return new ManualCompactionResult(compactedSession, compacted);
    }

    public async Task<ContextBudgetSnapshot> ComputeBudgetAsync(
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        // Prefer the event-log model surface so the meter matches outbound ResolveModelAsync.
        var modelHistory = await _sessionSurface.ResolveModelAsync(session, cancellationToken)
            .ConfigureAwait(false);
        var tools = toolRouter.ListTools();
        var frozen = promptOrchestrator.PrepareForTurn(session, tools);
        var runtimeContext = promptOrchestrator.BuildRuntimeContext(session, tools);
        // Share the resolver with the agent loop so a manual recalculation reports exactly the same
        // numbers as the streaming path: same calibration multiplier, same measured prompt_tokens.
        return ContextBudgetResolver.Resolve(
            frozen.Text,
            tools,
            modelHistory,
            settings.ContextCompaction,
            settings.Model,
            tokenEstimatorCalibrator.GetMultiplier(session.Id),
            runtimeContext,
            frozen.Occupancy,
            promptPressureStore.GetLastMeasurement(session.Id));
    }

    /// <inheritdoc cref="ComputeBudgetAsync"/>
    public ContextBudgetSnapshot ComputeBudget(AgentSession session) =>
        ComputeBudgetAsync(session).GetAwaiter().GetResult();

    /// <summary>
    /// Drops any stored prompt measurement for the session. Called after the displayed context is
    /// cleared, so the stale (larger) measurement cannot inflate the freshly emptied meter.
    /// </summary>
    public void ClearPromptPressure(string sessionId) => promptPressureStore.Clear(sessionId);

    private static bool HasCompactionStructureChange(AgentSession session, HashSet<string> messageIdsBefore)
    {
        foreach (var message in session.Messages)
        {
            if (!messageIdsBefore.Contains(message.Id)
                && (message.Role == MessageRole.Compaction
                    || SummaryMessageBuilder.IsSummaryMessage(message)))
            {
                return true;
            }
        }

        var messageIdsAfter = session.Messages.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
        return messageIdsAfter.Count != messageIdsBefore.Count;
    }

    private IReadOnlyList<string> ResolveIgnorePatterns(AgentSession session) =>
        WorkspaceSessionResolver.ResolveIgnorePatterns(session, settings);
}
