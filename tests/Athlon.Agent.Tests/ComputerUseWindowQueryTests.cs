using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Regression for the session that listed "Steam" in windows while getApp("Steam") returned
/// app_not_found: bare tokens must not be forced through an exact process-name gate.
/// </summary>
public sealed class ComputerUseWindowQueryTests
{
    [Theory]
    [InlineData("Steam", "steamwebhelper", "Steam", true)]
    [InlineData("Steam", "steam", "steam", true)]
    [InlineData("Steam", "steamwebhelper", "steam", true)]
    [InlineData("街霸 6", "StreetFighter6", "街霸", true)]
    [InlineData("灵枢", "Athlon.Agent.App", "灵枢", true)]
    [InlineData("Notepad", "notepad", "notepad", true)]
    public void Matches_FreeFormAndSteamHelper(string title, string process, string query, bool expected) =>
        Assert.Equal(expected, ComputerUseWindowQuery.Matches(title, process, query));

    [Theory]
    [InlineData("Athlon", "msedgewebview2", "edge", false)]
    [InlineData("Athlon", "msedgewebview2", "Edge", false)]
    [InlineData("Microsoft Edge", "msedge", "edge", true)]
    [InlineData("Microsoft Edge", "msedge", "msedge", true)]
    [InlineData("Something Edge", "other", "edge", false)]
    public void Matches_ChromiumAliasesRequireMainProcess(
        string title,
        string process,
        string query,
        bool expected) =>
        Assert.Equal(expected, ComputerUseWindowQuery.Matches(title, process, query));

    [Fact]
    public void RelatedHelper_AcceptsSteamWebHelper_NotWebView()
    {
        Assert.True(ComputerUseWindowQuery.IsRelatedHelperProcess("steamwebhelper", "steam"));
        Assert.False(ComputerUseWindowQuery.IsRelatedHelperProcess("msedgewebview2", "msedge"));
        Assert.False(ComputerUseWindowQuery.IsRelatedHelperProcess("steam", "steam"));
    }

    [Theory]
    [InlineData("steamwebhelper", "steam", true)]
    [InlineData("steam", "steamwebhelper", true)]
    [InlineData("steam", "steam", true)]
    [InlineData("steamwebhelper", "steamwebhelper", true)]
    [InlineData("notepad", "steam", false)]
    [InlineData("msedgewebview2", "msedge", false)]
    public void MatchesProcessName_SteamFamilyBidirectional(
        string windowProcess,
        string filter,
        bool expected) =>
        Assert.Equal(expected, ComputerUseWindowQuery.MatchesProcessName(windowProcess, filter));
}
