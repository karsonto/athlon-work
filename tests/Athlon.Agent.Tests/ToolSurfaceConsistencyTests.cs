using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.Tools;
using Athlon.Agent.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Athlon.Agent.Tests;

public sealed class ToolSurfaceConsistencyTests
{
    [Fact]
    public void SurfaceGroups_AreNonEmpty_AndAlignedWithToolNames()
    {
        Assert.NotEmpty(ToolSurfaceGroups.WorkspaceFileTools);
        Assert.NotEmpty(ToolSurfaceGroups.BrowserTools);
        Assert.NotEmpty(ToolSurfaceGroups.TerminalTools);
        Assert.NotEmpty(ToolSurfaceGroups.McpGatewayTools);
        Assert.NotEmpty(ToolSurfaceGroups.RoomCatalogTools);
        Assert.NotEmpty(ToolSurfaceGroups.TeamsCatalogTools);

        Assert.Equal(ToolSurfaceGroups.WorkspaceFileTools, ToolSurfaceGroups.WorkerSafeTools);
        Assert.Contains(ToolNames.ExecuteCommand, ToolSurfaceGroups.TeamsCatalogTools);
        Assert.DoesNotContain(ToolNames.ExecuteCommand, ToolSurfaceGroups.WorkerSafeTools);
        Assert.Contains(ToolNames.RoomShareFile, ToolSurfaceGroups.RoomCatalogTools);
        Assert.Contains(ToolNames.McpSearch, ToolSurfaceGroups.McpGatewayTools);
        Assert.Contains(ToolNames.TerminalOpen, ToolSurfaceGroups.TerminalTools);
        Assert.Contains(ToolNames.BrowserTabs, ToolSurfaceGroups.BrowserTools);
        Assert.Contains(ToolNames.BrowserNavigate, ToolSurfaceGroups.BrowserTools);
    }

    [Fact]
    public void RoomAndTeamsCatalogs_ReferenceSharedSurface()
    {
        Assert.Equal(ToolSurfaceGroups.RoomCatalogTools, RoomAgentProfileStore.CatalogTools);
        Assert.Equal(ToolSurfaceGroups.WorkerSafeTools, TeamToolDefaults.WorkerSafeTools);
        Assert.True(ToolSurfaceGroups.TeamsCatalogTools.SequenceEqual(
            ToolSurfaceGroups.WorkspaceFileTools.Append(ToolNames.ExecuteCommand)));
    }

    [Fact]
    public void LegacyAliasTargets_ResolveToKnownSurfaceNames()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ToolSurfaceGroups.RoomCatalogTools
                     .Concat(ToolSurfaceGroups.TeamsCatalogTools)
                     .Concat(ToolSurfaceGroups.TerminalTools)
                     .Concat(ToolSurfaceGroups.McpGatewayTools)
                     .Concat(
                     [
                         ToolNames.Memory,
                         ToolNames.Session,
                         ToolNames.Subagent,
                         ToolNames.KnowledgeSearch,
                         ToolNames.LoadSkillThroughPath,
                         ToolNames.AskUser,
                         ToolNames.TodoWrite,
                         ToolNames.PublishPlan,
                         ToolNames.DiagnoseLogs
                     ]))
        {
            known.Add(name);
        }

        foreach (var (legacy, target) in ToolLegacyAliases.Map)
        {
            Assert.False(string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase),
                $"Alias '{legacy}' should not map to itself.");
            Assert.Contains(target, known);
        }
    }

    [Fact]
    public async Task InfrastructureDi_RegistersSharedLocalSurfaces()
    {
        var services = new ServiceCollection();
        services.AddAthlonInfrastructure();
        var provider = services.BuildServiceProvider();
        try
        {
            var registered = provider.GetServices<IAgentTool>()
                .Select(tool => tool.Definition.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var name in ToolSurfaceGroups.WorkspaceFileTools
                         .Concat(ToolSurfaceGroups.TeamsCatalogTools)
                         .Concat(ToolSurfaceGroups.BrowserTools)
                         .Concat(ToolSurfaceGroups.TerminalTools)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Assert.Contains(name, registered);
            }

            // room_share_file lives in Infrastructure (RoomShareFileTool) for room @agent turns.
            Assert.Contains(ToolNames.RoomShareFile, registered);
        }
        finally
        {
            if (provider is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else
            {
                provider.Dispose();
            }
        }
    }

    [Fact]
    public void PromptTestTools_AdvertiseTerminalSurface()
    {
        var names = PromptTestTools.WithTerminalSurface().Select(tool => tool.Name).ToArray();
        Assert.Equal(ToolSurfaceGroups.TerminalTools, names);
    }
}
