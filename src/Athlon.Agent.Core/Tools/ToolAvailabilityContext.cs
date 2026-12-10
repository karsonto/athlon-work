using Athlon.Agent.Core.Debug;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Plan;

namespace Athlon.Agent.Core.Tools;

/// <summary>Per-turn snapshot used to decide which local tools are advertised/invokable.</summary>
public sealed record ToolAvailabilityContext(
    bool ComputerUseActive,
    bool HasWorkspace,
    WorkspaceKind WorkspaceKind,
    SessionAgentMode Mode,
    bool BrowserTabOpen,
    bool TerminalTabOpen,
    bool KnowledgeEnabled,
    DebugPhase? ActiveDebugPhase = null,
    PlanPhase? ActivePlanPhase = null,
    bool TeamTurnActive = false,
    bool RoomTurnActive = false);

/// <summary>
/// Lightweight ambient flag set by <c>RoomAgentTurnScope</c> so core/infrastructure
/// availability policies know when a LAN room @agent turn is active.
/// </summary>
public static class RoomTurnAmbientState
{
    private static readonly AsyncLocal<bool> Active = new();

    public static bool IsActive => Active.Value;

    public static IDisposable Enter()
    {
        var previous = Active.Value;
        Active.Value = true;
        return new Scope(previous);
    }

    private sealed class Scope(bool previous) : IDisposable
    {
        public void Dispose() => Active.Value = previous;
    }
}
