using System.Text;
using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure;

public sealed record WorkspaceFileOpenResult(
    bool Succeeded,
    string? Content,
    string? ErrorMessage,
    string? FullPath = null);

public sealed record WorkspaceFileSaveResult(bool Succeeded, string? ErrorMessage);

public sealed class WorkspaceFileEditorService(
    WorkspaceGuard guard,
    AppSettings settings,
    ISshWorkspaceClient sshClient)
{
    public Task<WorkspaceFileOpenResult> TryOpenAsync(string path, CancellationToken cancellationToken = default) =>
        guard.CurrentKind == WorkspaceKind.Ssh
            ? TryOpenRemoteAsync(path, cancellationToken)
            : TryOpenLocalAsync(path, cancellationToken);

    public Task<WorkspaceFileSaveResult> SaveAsync(string path, string content, CancellationToken cancellationToken = default) =>
        guard.CurrentKind == WorkspaceKind.Ssh
            ? SaveRemoteAsync(path, content, cancellationToken)
            : SaveLocalAsync(path, content, cancellationToken);

    private async Task<WorkspaceFileOpenResult> TryOpenLocalAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new WorkspaceFileOpenResult(false, null, "文件不存在。");
        }

        if (Directory.Exists(path))
        {
            return new WorkspaceFileOpenResult(false, null, "无法打开目录。");
        }

        var fullPath = Path.GetFullPath(path);
        if (!guard.IsInsideWorkspace(fullPath))
        {
            return new WorkspaceFileOpenResult(false, null, "只能打开工作区内的文件。");
        }

        var (length, lengthError) = ReadLocalLength(fullPath);
        if (lengthError is not null)
        {
            return new WorkspaceFileOpenResult(false, null, lengthError);
        }

        var maxBytes = settings.FileRead.MaxFileBytes;
        if (length > maxBytes)
        {
            return new WorkspaceFileOpenResult(
                false,
                null,
                $"文件过大（{length:N0} 字节），编辑器上限为 {maxBytes:N0} 字节。");
        }

        var (content, readError) = await TryIoAsync(
            () => File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken)).ConfigureAwait(false);
        return readError is null
            ? new WorkspaceFileOpenResult(true, content, null, fullPath)
            : new WorkspaceFileOpenResult(false, null, readError);
    }

    private async Task<WorkspaceFileOpenResult> TryOpenRemoteAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new WorkspaceFileOpenResult(false, null, "文件不存在。");
        }

        if (!sshClient.IsConnected)
        {
            return new WorkspaceFileOpenResult(false, null, "SSH 未连接。");
        }

        var fullPath = guard.Normalize(path);
        if (!guard.IsInsideWorkspace(fullPath))
        {
            return new WorkspaceFileOpenResult(false, null, "只能打开工作区内的文件。");
        }

        var (info, infoError) = await TryIoAsync(
            () => sshClient.TryGetFileInfoAsync(fullPath, cancellationToken)).ConfigureAwait(false);
        if (infoError is not null)
        {
            return new WorkspaceFileOpenResult(false, null, infoError);
        }

        if (info is null || info.IsDirectory)
        {
            return new WorkspaceFileOpenResult(false, null, "文件不存在。");
        }

        var maxBytes = settings.FileRead.MaxFileBytes;
        if (info.Length > maxBytes)
        {
            return new WorkspaceFileOpenResult(
                false,
                null,
                $"文件过大（{info.Length:N0} 字节），编辑器上限为 {maxBytes:N0} 字节。");
        }

        var (content, readError) = await TryIoAsync(
            () => sshClient.ReadTextAsync(fullPath, cancellationToken)).ConfigureAwait(false);
        return readError is null
            ? new WorkspaceFileOpenResult(true, content, null, fullPath)
            : new WorkspaceFileOpenResult(false, null, readError);
    }

    private async Task<WorkspaceFileSaveResult> SaveLocalAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new WorkspaceFileSaveResult(false, "未指定文件路径。");
        }

        var fullPath = Path.GetFullPath(path);
        if (!guard.IsInsideWorkspace(fullPath))
        {
            return new WorkspaceFileSaveResult(false, "只能保存工作区内的文件。");
        }

        var writeError = await TryActionAsync(
            () => AtomicFile.WriteAllTextAsync(fullPath, content, cancellationToken)).ConfigureAwait(false);
        return writeError is null
            ? new WorkspaceFileSaveResult(true, null)
            : new WorkspaceFileSaveResult(false, writeError);
    }

    private async Task<WorkspaceFileSaveResult> SaveRemoteAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new WorkspaceFileSaveResult(false, "未指定文件路径。");
        }

        if (!sshClient.IsConnected)
        {
            return new WorkspaceFileSaveResult(false, "SSH 未连接。");
        }

        var fullPath = guard.Normalize(path);
        if (!guard.IsInsideWorkspace(fullPath))
        {
            return new WorkspaceFileSaveResult(false, "只能保存工作区内的文件。");
        }

        var writeError = await TryActionAsync(
            () => sshClient.WriteTextAsync(fullPath, content, cancellationToken)).ConfigureAwait(false);
        return writeError is null
            ? new WorkspaceFileSaveResult(true, null)
            : new WorkspaceFileSaveResult(false, writeError);
    }

    /// <summary>Local file length, or the IO error text when the file cannot be inspected.</summary>
    private static (long Length, string? Error) ReadLocalLength(string fullPath)
    {
        try
        {
            return (new FileInfo(fullPath).Length, null);
        }
        catch (Exception exception)
        {
            return (0, exception.Message);
        }
    }

    /// <summary>
    /// Awaits an IO read and reports failure as text instead of throwing, so the local and remote
    /// paths share one shape: the caller only decides what message to build. <c>Value</c> is only
    /// meaningful when <c>Error</c> is null. Unconstrained on purpose: callers pass both
    /// <c>string</c> and <c>SshFileInfo?</c>, and a <c>where T : class</c> constraint would raise
    /// CS8634 for the nullable one.
    /// </summary>
    private static async Task<(T Value, string? Error)> TryIoAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return (await read().ConfigureAwait(false), null);
        }
        catch (Exception exception)
        {
            return (default!, exception.Message);
        }
    }

    /// <summary>Awaits an IO action; returns the error text, or null when it completed.</summary>
    private static async Task<string?> TryActionAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }
}
