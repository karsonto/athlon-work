using System.IO;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Infrastructure.Room;

/// <summary>Share a workspace file into the active LAN chat room as an attachment bubble.</summary>
public sealed class RoomShareFileTool(
    RoomStore roomStore,
    WorkspaceGuard workspaceGuard,
    AppSettings settings,
    RoomSshAttachmentService sshAttachments,
    IRoomSandboxBackendResolver sandboxResolver,
    IAppPathProvider paths) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        "room_share_file",
        "Share a workspace file into the LAN chat room so all members can download it. "
            + "Use after creating or editing a document (e.g. Word/docx) that should appear in the room. "
            + "In cloud sandbox mode pass a /workspace/... path; the file is fetched from the remote session.",
        ToolSchema.Object()
            .String("path", "Absolute or workspace-relative path of the file to share.", required: true, minLength: 1)
            .String("caption", "Optional short note posted with the file.")
            .Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var turn = RoomAgentTurnScope.Current?.Options;
        var roomId = turn?.RoomId;
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return ToolResult.Failure(
                "Unavailable",
                "room_share_file is only available during a room @agent turn.");
        }

        if (!invocation.Arguments.TryGetString("path", out var rawPath) || string.IsNullOrWhiteSpace(rawPath))
        {
            return ToolResult.Failure("Invalid arguments", "path is required.");
        }

        rawPath = rawPath.Trim();
        string normalizedPath;
        try
        {
            normalizedPath = workspaceGuard.Normalize(rawPath);
            if (workspaceGuard.HasConfiguredWorkspace && !workspaceGuard.IsInsideWorkspace(normalizedPath))
            {
                return ToolResult.Failure(
                    "Outside workspace",
                    "Path must be inside the active workspace.");
            }
        }
        catch (Exception ex)
        {
            return ToolResult.Failure("Path error", ex.Message);
        }

        var caption = invocation.Arguments.TryGetString("caption", out var cap) ? cap : null;
        var binding = RoomWorkspaceBinding.Resolve(settings, roomStore.GetRoom(roomId));

        try
        {
            if (binding.IsSsh)
            {
                var attachment = await sshAttachments
                    .ShareRemoteFileAsync(roomId, normalizedPath, caption, cancellationToken)
                    .ConfigureAwait(false);
                return ToolResult.Success(
                    $"Shared {attachment.FileName} ({attachment.Size} bytes) to the room.");
            }

            var room = roomStore.GetRoom(roomId);
            var hostWorkspaceRoot = turn?.HostWorkspaceRoot ?? room?.WorkspaceRoot;

            string hostFilePath;
            if (turn?.UseContainerPaths == true)
            {
                hostFilePath = await MaterializeContainerPathAsync(
                        roomId,
                        normalizedPath,
                        hostWorkspaceRoot,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await MaterializeFromCloudSandboxIfNeededAsync(
                        roomId,
                        room,
                        normalizedPath,
                        hostWorkspaceRoot,
                        cancellationToken)
                    .ConfigureAwait(false);
                hostFilePath = normalizedPath;
            }

            if (string.IsNullOrWhiteSpace(hostFilePath) || !File.Exists(hostFilePath))
            {
                return ToolResult.Failure("Not found", $"File not found: {rawPath}");
            }

            // Reference the workspace file in place — no second copy under rooms/ or user-upload.
            var localAttachment = roomStore.SaveAttachmentFromPath(roomId, hostFilePath, hostWorkspaceRoot);

            var kind = localAttachment.IsImage ? "image" : "file";
            roomStore.AppendMessage(roomId, new RoomMessage
            {
                SenderId = RoomAgentIds.SenderId,
                DisplayName = RoomAgentIds.DisplayName,
                Kind = kind,
                Text = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
                Attachments = [localAttachment],
                CreatedAt = DateTimeOffset.UtcNow
            });

            return ToolResult.Success(
                $"Shared {localAttachment.FileName} ({localAttachment.Size} bytes) to the room.");
        }
        catch (Exception ex)
        {
            return ToolResult.Failure("Share failed", ex.Message);
        }
    }

    /// <summary>
    /// Cloud container-native path → read via gRPC → write under host sync root for room attachment.
    /// </summary>
    private async Task<string> MaterializeContainerPathAsync(
        string roomId,
        string containerPath,
        string? hostWorkspaceRoot,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(hostWorkspaceRoot))
        {
            throw new InvalidOperationException("云沙箱分享需要本机工作区路径。");
        }

        if (!RemotePathNormalizer.IsUnderRoot(containerPath, RoomSandboxPathMap.ContainerWorkspaceRoot))
        {
            throw new InvalidOperationException("Path must be under /workspace.");
        }

        var sandbox = sandboxResolver.Resolve(RoomAgentRuntimeModes.CloudSandbox)
            ?? throw new InvalidOperationException("云沙箱后端不可用。");

        var bytes = await sandbox.ReadFileAsync(roomId, containerPath, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            if (!await sandbox.PathExistsAsync(roomId, containerPath, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException("File not found in cloud sandbox.", containerPath);
            }

            bytes = Array.Empty<byte>();
        }

        var relative = containerPath.Length == RoomSandboxPathMap.ContainerWorkspaceRoot.Length
            ? string.Empty
            : containerPath[(RoomSandboxPathMap.ContainerWorkspaceRoot.Length)..].TrimStart('/');
        var hostRoot = Path.GetFullPath(hostWorkspaceRoot);
        var hostPath = string.IsNullOrEmpty(relative)
            ? hostRoot
            : Path.GetFullPath(Path.Combine(hostRoot, relative.Replace('/', Path.DirectorySeparatorChar)));

        var dir = Path.GetDirectoryName(hostPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(hostPath, bytes, cancellationToken).ConfigureAwait(false);
        return hostPath;
    }

    /// <summary>Legacy host-path materialize for non-container cloud turns (should be unused).</summary>
    private async Task MaterializeFromCloudSandboxIfNeededAsync(
        string roomId,
        RoomInfo? room,
        string fullPath,
        string? workspaceRoot,
        CancellationToken cancellationToken)
    {
        if (room is null
            || !RoomAgentRuntimeModes.IsCloudSandbox(room.AgentRuntimeMode)
            || string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return;
        }

        var sandbox = sandboxResolver.Resolve(room.AgentRuntimeMode);
        if (sandbox is null)
        {
            return;
        }

        RoomSandboxPathMap map;
        try
        {
            map = new RoomSandboxPathMap(workspaceRoot, paths.SkillsPath);
        }
        catch
        {
            return;
        }

        var containerPath = map.ToContainer(fullPath);
        if (string.IsNullOrWhiteSpace(containerPath))
        {
            return;
        }

        byte[]? bytes;
        try
        {
            bytes = await sandbox.ReadFileAsync(roomId, containerPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            bytes = null;
        }

        if (bytes is null || bytes.Length == 0)
        {
            try
            {
                if (!await sandbox.PathExistsAsync(roomId, containerPath, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                bytes ??= Array.Empty<byte>();
            }
            catch
            {
                return;
            }
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken).ConfigureAwait(false);
    }
}
