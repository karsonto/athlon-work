namespace Athlon.Agent.App.Services.Workspace;

/// <summary>Resolves the per-session workspace pane bag for UI and automation hosts.</summary>
public interface IWorkspacePaneResolver
{
    string? DisplayedSessionId { get; }

    SessionWorkspacePaneBag GetOrCreateBag(string sessionId);

    bool TryGetBag(string sessionId, out SessionWorkspacePaneBag? bag);

    bool IsDisplayedSession(string sessionId);
}
