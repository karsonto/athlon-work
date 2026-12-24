using Athlon.Agent.Core.Browser;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Memory;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.Core.Tools;

/// <summary>Maps an <see cref="IAgentTool"/> to <see cref="ToolFacet"/> flags.</summary>
public static class ToolFacetClassifier
{
    private static readonly HashSet<string> WriteFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ToolNames.FileWrite,
        ToolNames.FileEdit,
        ToolNames.ApplyPatch
    };

    private static readonly HashSet<string> ShellToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ToolNames.ExecuteCommand
    };

    public static ToolFacet Classify(IAgentTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var facets = ToolFacet.None;
        var name = tool.Definition.Name;

        if (tool is IComputerUseTool)
        {
            facets |= ToolFacet.ComputerUse;
        }

        if (tool is ILocalWorkspaceTool)
        {
            facets |= ToolFacet.LocalWorkspace;
        }

        if (tool is IRemoteWorkspaceTool)
        {
            facets |= ToolFacet.RemoteWorkspace;
        }

        if (tool is IBrowserTool)
        {
            facets |= ToolFacet.Browser;
        }

        if (tool is ITerminalTool)
        {
            facets |= ToolFacet.Terminal;
        }

        if (tool is IHarnessTool)
        {
            facets |= ToolFacet.HarnessTodo;
        }

        if (tool is Athlon.Agent.Core.Plan.IPlanDocumentTool)
        {
            facets |= ToolFacet.PlanDocument;
        }

        if (tool is ISubAgentTool)
        {
            facets |= ToolFacet.SubAgent;
        }

        if (tool is ILongTermMemoryTool)
        {
            facets |= ToolFacet.Memory;
        }

        if (tool is IGlobalKnowledgeTool)
        {
            facets |= ToolFacet.Knowledge;
        }

        if (string.Equals(name, ToolNames.BrowserNavigate, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ToolNames.BrowserTabs, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, ToolNames.BrowserRecording, StringComparison.OrdinalIgnoreCase))
        {
            facets |= ToolFacet.BrowserBootstrap;
        }

        if (string.Equals(name, ToolNames.TerminalOpen, StringComparison.OrdinalIgnoreCase))
        {
            facets |= ToolFacet.TerminalBootstrap;
        }

        if (WriteFileNames.Contains(name))
        {
            facets |= ToolFacet.WriteFileOrShell;
        }

        if (ShellToolNames.Contains(name))
        {
            facets |= ToolFacet.Shell;
        }

        if (tool is ITeamLeaderTool || name.StartsWith("team_", StringComparison.OrdinalIgnoreCase))
        {
            facets |= ToolFacet.Team;
        }

        if (name.StartsWith("room_", StringComparison.OrdinalIgnoreCase))
        {
            facets |= ToolFacet.Room;
        }

        if (string.Equals(name, ToolNames.DiagnoseLogs, StringComparison.OrdinalIgnoreCase))
        {
            facets |= ToolFacet.DebugDiagnostic;
        }

        return facets;
    }
}
