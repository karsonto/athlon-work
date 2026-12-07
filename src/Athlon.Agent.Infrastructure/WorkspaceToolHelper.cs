using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure;

internal static class WorkspaceToolHelper
{
    public static bool TryResolveNormalizedPath(
        ToolInvocation invocation,
        WorkspaceGuard guard,
        out string fullPath,
        out ToolResult error,
        bool requireInsideWorkspace = true)
    {
        if (!ToolArguments.TryGetNormalizedPath(invocation, out var path, out error))
        {
            fullPath = string.Empty;
            return false;
        }

        fullPath = guard.Normalize(path);
        if (!requireInsideWorkspace)
        {
            error = ToolResult.Success("OK");
            return true;
        }

        return TryEnsureInsideWorkspace(guard, ref fullPath, out error);
    }

    public static bool TryResolveOptionalNormalizedPath(
        ToolInvocation invocation,
        WorkspaceGuard guard,
        out string fullPath,
        out ToolResult error,
        string defaultPath = ".",
        bool requireInsideWorkspace = true)
    {
        if (!ToolArguments.TryGetOptionalNormalizedPath(invocation, out var path, out error, defaultPath))
        {
            fullPath = string.Empty;
            return false;
        }

        fullPath = guard.Normalize(path);
        if (!requireInsideWorkspace)
        {
            error = ToolResult.Success("OK");
            return true;
        }

        return TryEnsureInsideWorkspace(guard, ref fullPath, out error);
    }

    private static bool TryEnsureInsideWorkspace(WorkspaceGuard guard, ref string fullPath, out ToolResult error)
    {
        if (guard.HasConfiguredWorkspace && !guard.IsInsideWorkspace(fullPath))
        {
            error = ToolResult.Failure("Outside workspace", fullPath);
            fullPath = string.Empty;
            return false;
        }

        error = ToolResult.Success("OK");
        return true;
    }

    /// <summary>
    /// Resolves a symlinked file to the file it points at, so a write updates the target instead
    /// of replacing the link with a regular file. The target must also be inside the workspace.
    /// </summary>
    public static bool TryResolveWriteTarget(
        WorkspaceGuard guard,
        string fullPath,
        string modelPath,
        out string writePath,
        out ToolResult error)
    {
        writePath = fullPath;
        error = ToolResult.Success("OK");
        FileSystemInfo? target;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.LinkTarget is null)
            {
                return true;
            }

            target = info.ResolveLinkTarget(returnFinalTarget: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ToolResult.Failure("Invalid path", $"Cannot resolve symlink '{ToolPathNormalizer.ForModel(modelPath)}': {ex.Message}");
            return false;
        }

        if (target is null || !target.Exists)
        {
            error = ToolResult.Failure("Invalid path", $"'{ToolPathNormalizer.ForModel(modelPath)}' is a broken symlink.");
            return false;
        }

        if (guard.HasConfiguredWorkspace && !guard.IsInsideWorkspace(target.FullName))
        {
            error = ToolResult.Failure(
                "Outside workspace",
                $"'{ToolPathNormalizer.ForModel(modelPath)}' is a symlink to a file outside the workspace; it was not modified.");
            return false;
        }

        writePath = target.FullName;
        return true;
    }

    public static string ToAuditPath(WorkspaceGuard guard, string fullPath)
    {
        try
        {
            var root = guard.Normalize(".");
            return ToolPathNormalizer.ForModel(Path.GetRelativePath(root, fullPath));
        }
        catch
        {
            return ToolPathNormalizer.ForModel(fullPath);
        }
    }

    public static Task AuditAsync(
        AuditLogService audit,
        string toolName,
        object payload,
        CancellationToken cancellationToken) =>
        audit.WriteAsync(toolName, payload, cancellationToken);
}
