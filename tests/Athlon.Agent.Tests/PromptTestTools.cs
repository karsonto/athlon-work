using Athlon.Agent.Core;
using Athlon.Agent.Core.Tools;

namespace Athlon.Agent.Tests;

/// <summary>Fixture helpers so prompt contributor tests advertise the shared tool surface.</summary>
internal static class PromptTestTools
{
    public static IReadOnlyList<ToolDefinition> WithTerminalSurface() =>
        DefinitionsFor(ToolSurfaceGroups.TerminalTools);

    public static IReadOnlyList<ToolDefinition> WithBrowserSurface() =>
        DefinitionsFor(ToolSurfaceGroups.BrowserTools);

    public static IReadOnlyList<ToolDefinition> WithWorkspaceFileSurface() =>
        DefinitionsFor(ToolSurfaceGroups.WorkspaceFileTools);

    public static IReadOnlyList<ToolDefinition> DefinitionsFor(IReadOnlyList<string> names) =>
        names.Select(name => new ToolDefinition(name, name, ToolSchema.Object().Build())).ToArray();
}
