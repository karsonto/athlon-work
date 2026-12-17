using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Core.Teams;

namespace Athlon.Agent.Tests;

public sealed class RoomAgentProfileStoreTests
{
    [Fact]
    public void CatalogTools_UsesMergedBrowserToolNames()
    {
        Assert.Contains("browser_aria_query", RoomAgentProfileStore.CatalogTools);
        Assert.Contains("browser_devtools", RoomAgentProfileStore.CatalogTools);
        Assert.DoesNotContain("browser_read_aria_tree", RoomAgentProfileStore.CatalogTools);
        Assert.DoesNotContain("browser_get_cookies", RoomAgentProfileStore.CatalogTools);
        Assert.DoesNotContain("browser_network_list", RoomAgentProfileStore.CatalogTools);
    }

    [Fact]
    public void ResolveToolAllowList_MigratesLegacyBrowserToolNames()
    {
        var profile = new AgentProfile
        {
            Id = RoomAgentIds.ProfileId,
            Name = "Room Agent",
            ToolAllowList =
            [
                "file_read",
                "browser_read_aria_tree",
                "browser_find_aria_nodes",
                "browser_network_list",
                "browser_get_cookies",
                "background_command",
                "room_share_file"
            ]
        };

        var list = RoomAgentProfileStore.ResolveToolAllowList(profile);

        Assert.Contains("file_read", list);
        Assert.Contains("browser_aria_query", list);
        Assert.Contains("browser_devtools", list);
        Assert.Contains("execute_command", list);
        Assert.Contains("room_share_file", list);
        Assert.DoesNotContain("browser_read_aria_tree", list);
        Assert.DoesNotContain("browser_find_aria_nodes", list);
        Assert.DoesNotContain("browser_network_list", list);
        Assert.DoesNotContain("browser_get_cookies", list);
        Assert.DoesNotContain("background_command", list);
        Assert.Equal(1, list.Count(t => string.Equals(t, "browser_aria_query", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, list.Count(t => string.Equals(t, "browser_devtools", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void CatalogTools_IsWithinAdvertisementBudget()
    {
        Assert.True(RoomAgentProfileStore.CatalogTools.Count <= Athlon.Agent.Core.Tools.ToolAdvertisementLimits.MaxAdvertisedTools);
        Assert.DoesNotContain("background_command", RoomAgentProfileStore.CatalogTools);
    }
}
