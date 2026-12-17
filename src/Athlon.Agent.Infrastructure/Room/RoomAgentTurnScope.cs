using Athlon.Agent.Core.Tools;

namespace Athlon.Agent.Infrastructure.Room;

public sealed record RoomAgentTurnOptions(
    string RoomId,
    string AgentRuntimeMode = RoomAgentRuntimeModes.Local,
    RoomSandboxPathMap? PathMap = null,
    /// <summary>Host workspace used for cloud sync / attachment materialization.</summary>
    string? HostWorkspaceRoot = null,
    /// <summary>When true, model-facing and tool paths are container Unix paths (/workspace).</summary>
    bool UseContainerPaths = false);

/// <summary>Ambient scope so room-only tools know the active room.</summary>
public sealed class RoomAgentTurnScope : IDisposable
{
    private static readonly AsyncLocal<RoomAgentTurnScope?> Ambient = new();
    private readonly RoomAgentTurnScope? _previous;
    private readonly IDisposable _ambientRoomTurn;

    private RoomAgentTurnScope(RoomAgentTurnOptions options)
    {
        _previous = Ambient.Value;
        Options = options;
        Ambient.Value = this;
        _ambientRoomTurn = RoomTurnAmbientState.Enter();
    }

    public RoomAgentTurnOptions Options { get; }

    public static RoomAgentTurnScope? Current => Ambient.Value;

    public static IDisposable Enter(RoomAgentTurnOptions options) => new RoomAgentTurnScope(options);

    public void Dispose()
    {
        _ambientRoomTurn.Dispose();
        Ambient.Value = _previous;
    }
}
