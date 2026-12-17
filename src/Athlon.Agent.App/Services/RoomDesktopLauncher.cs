using System.Diagnostics;
using Athlon.Agent.App.Localization;
using Athlon.Agent.Infrastructure.Room;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Desktop-only Room entry: start/restore the LAN room server and open the browser UI.
/// Keeps <see cref="AthlonRoomServer"/> / <see cref="RoomAgentBridge"/> out of MainShell's ctor surface.
/// </summary>
public sealed class RoomDesktopLauncher(
    AthlonRoomServer roomServer,
    RoomAgentBridge roomAgentBridge,
    IUserNotifier notifier)
{
    public async Task OpenChatRoomAsync()
    {
        try
        {
            if (!roomServer.IsRunning || roomServer.ActiveRoomIds.Count == 0)
            {
                // Resume rooms that still exist on disk (same invite tokens). Only create a
                // fresh room when there is nothing to restore.
                await roomServer.EnsureListenerAndRestoreRoomsAsync().ConfigureAwait(true);
                if (roomServer.ActiveRoomIds.Count == 0)
                {
                    // Workspace must be set manually in the Web room settings — do not inherit the shell workspace.
                    await roomServer.StartOrCreateRoomAsync().ConfigureAwait(true);
                }
            }

            roomAgentBridge.AttachToActiveRoom();

            if (!roomServer.IsLanReachable
                && !string.IsNullOrWhiteSpace(roomServer.BindWarning))
            {
                notifier.Warning(
                    "Shell_ChatRoom",
                    "Shell_ChatRoomBindLoopbackOnly",
                    roomServer.Port.ToString(),
                    roomServer.BindHint);
            }

            var url = $"http://127.0.0.1:{roomServer.Port}/";
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            notifier.Warning("Shell_ChatRoom", "Shell_ChatRoomStartFailed", exception.Message);
        }
    }
}
