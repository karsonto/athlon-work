using System.IO;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services.Workspace;

/// <summary>Builds a read-only workspace context snapshot for a session without mutating the shell's active context.</summary>
internal static class SessionWorkspaceContextFactory
{
    public static IActiveWorkspaceContext FromSession(AgentSession session, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(session.ActiveWorkspace))
        {
            return new SnapshotWorkspaceContext(null, WorkspaceKind.Local, null, null, Array.Empty<string>());
        }

        var match = WorkspaceSessionResolver.FindMatch(session, settings);
        var kind = match?.WorkspaceKind
            ?? (string.IsNullOrWhiteSpace(session.ActiveWorkspaceId) ? WorkspaceKind.Local : WorkspaceKind.Ssh);
        var root = kind == WorkspaceKind.Ssh
            ? RemotePathNormalizer.NormalizeRoot(session.ActiveWorkspace)
            : Path.GetFullPath(session.ActiveWorkspace);
        var ignore = WorkspaceSessionBridge.ResolveIgnorePatterns(match, settings);
        return new SnapshotWorkspaceContext(
            root,
            kind,
            match?.Id ?? session.ActiveWorkspaceId,
            match?.Name,
            ignore);
    }

    private sealed class SnapshotWorkspaceContext : IActiveWorkspaceContext
    {
        public SnapshotWorkspaceContext(
            string? rootPath,
            WorkspaceKind kind,
            string? workspaceId,
            string? displayName,
            IReadOnlyList<string> ignorePatterns)
        {
            RootPath = rootPath;
            Kind = kind;
            WorkspaceId = workspaceId;
            DisplayName = displayName;
            IgnorePatterns = ignorePatterns;
        }

        public string? RootPath { get; private set; }
        public string? DisplayName { get; private set; }
        public IReadOnlyList<string> IgnorePatterns { get; private set; }
        public WorkspaceKind Kind { get; private set; }
        public string? WorkspaceId { get; private set; }

        public void SetWorkspace(
            string? rootPath,
            string? displayName = null,
            IReadOnlyList<string>? ignorePatterns = null) =>
            SetWorkspace(rootPath, WorkspaceKind.Local, null, displayName, ignorePatterns);

        public void SetWorkspace(
            string? rootPath,
            WorkspaceKind kind,
            string? workspaceId,
            string? displayName = null,
            IReadOnlyList<string>? ignorePatterns = null)
        {
            RootPath = rootPath;
            Kind = kind;
            WorkspaceId = workspaceId;
            DisplayName = displayName;
            IgnorePatterns = ignorePatterns ?? Array.Empty<string>();
        }
    }
}
