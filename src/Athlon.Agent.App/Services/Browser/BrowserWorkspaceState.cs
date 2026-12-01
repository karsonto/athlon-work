using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.App.Services.Browser;

public sealed class BrowserWorkspaceState : IBrowserWorkspaceState
{
    private readonly IWorkspacePaneResolver _resolver;
    private readonly IAgentRunContextAccessor _runContext;

    public BrowserWorkspaceState(
        IWorkspacePaneResolver resolver,
        IAgentRunContextAccessor runContext)
    {
        _resolver = resolver;
        _runContext = runContext;
    }

    public bool HasOpenBrowserTab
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

            return bag.Tabs.OfType<BrowserWorkspaceTabViewModel>().Any();
        }
    }
}
