using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.App.Services.Terminal;

public sealed class TerminalWorkspaceState : ITerminalWorkspaceState
{
    private readonly IWorkspacePaneResolver _resolver;
    private readonly IAgentRunContextAccessor _runContext;

    public TerminalWorkspaceState(
        IWorkspacePaneResolver resolver,
        IAgentRunContextAccessor runContext)
    {
        _resolver = resolver;
        _runContext = runContext;
    }

    public bool HasOpenTerminalTab
    {
        get
        {
            var sessionId = _runContext.Current?.SessionId ?? _resolver.DisplayedSessionId;
            if (string.IsNullOrWhiteSpace(sessionId)
                || !_resolver.TryGetBag(sessionId, out var bag)
                || bag is null)
            {
                return false;
            }

            return bag.Tabs.OfType<TerminalWorkspaceTabViewModel>().Any();
        }
    }
}
