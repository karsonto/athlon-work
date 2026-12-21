using Athlon.Agent.Core;
using Athlon.Agent.Core.Memory;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Core.Middleware;

public sealed class PostTurnMemoryMiddleware(
    IPostTurnMemoryProcessor memoryProcessor,
    AppSettings settings,
    IAppLogger logger,
    SessionSurfaceAccess? sessionSurface = null) : AgentTurnMiddlewareBase
{
    private readonly IAppLogger _logger = logger.ForContext("PostTurnMemoryMiddleware");
    private readonly SessionSurfaceAccess _sessionSurface = sessionSurface ?? new SessionSurfaceAccess();

    public override async ValueTask OnTurnCompletedAsync(
        AgentTurnInvocation invocation,
        CancellationToken cancellationToken)
    {
        // Session memory needs a workspace, but the account-level habit profile does not: a chat-only
        // session still teaches the agent how this person wants to be talked to.
        var workspaceBound = !string.IsNullOrWhiteSpace(invocation.Session.ActiveWorkspace)
            || !string.IsNullOrWhiteSpace(invocation.Session.ActiveWorkspaceId);
        if (!workspaceBound && !settings.Profile.Enabled)
        {
            return;
        }

        var modelHistory = await _sessionSurface.ResolveModelAsync(invocation.Session, cancellationToken)
            .ConfigureAwait(false);
        var captured = new MemoryTurnContext(
            modelHistory,
            invocation.EnvironmentPrompt,
            invocation.Tools);
        var sessionId = invocation.Session.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await memoryProcessor.ProcessAsync(captured, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.Debug("Post-turn memory flush cancelled for session {SessionId}", sessionId);
            }
            catch (Exception ex)
            {
                _logger.Warning("Post-turn memory flush failed: {Error}", ex.Message);
            }
        }, cancellationToken);
    }
}
