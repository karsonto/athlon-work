using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure;

public sealed class ActiveWorkspaceContext : IActiveWorkspaceContext
{
    public string? RootPath { get; private set; }
    public string? DisplayName { get; private set; }
    public IReadOnlyList<string> IgnorePatterns { get; private set; } = WorkspaceIgnoreDefaults.BuiltIn;
    public WorkspaceKind Kind { get; private set; } = WorkspaceKind.Local;
    public string? WorkspaceId { get; private set; }

    public void SetWorkspace(string? rootPath, string? displayName = null, IReadOnlyList<string>? ignorePatterns = null) =>
        SetWorkspace(rootPath, WorkspaceKind.Local, workspaceId: null, displayName, ignorePatterns);

    public void SetWorkspace(
        string? rootPath,
        WorkspaceKind kind,
        string? workspaceId,
        string? displayName = null,
        IReadOnlyList<string>? ignorePatterns = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            RootPath = null;
            DisplayName = null;
            IgnorePatterns = WorkspaceIgnoreDefaults.BuiltIn;
            Kind = WorkspaceKind.Local;
            WorkspaceId = null;
            return;
        }

        Kind = kind;
        WorkspaceId = string.IsNullOrWhiteSpace(workspaceId) ? null : workspaceId.Trim();
        RootPath = WorkspaceKinds.UsesUnixPaths(kind)
            ? RemotePathNormalizer.NormalizeRoot(rootPath)
            : Path.GetFullPath(rootPath);
        DisplayName = displayName
            ?? (WorkspaceKinds.UsesUnixPaths(kind)
                ? RemotePathNormalizer.GetFileName(RootPath)
                : PathUtil.DirectoryName(RootPath));
        IgnorePatterns = ignorePatterns is { Count: > 0 }
            ? ignorePatterns
            : WorkspaceIgnoreDefaults.BuiltIn;
    }
}
