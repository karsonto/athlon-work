using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Browsers should stay behind the user's work: activate / SendInput used to yank Edge forward.
/// </summary>
public sealed class ComputerUseBackgroundAppsTests
{
    [Theory]
    [InlineData("msedge", true)]
    [InlineData("msedgewebview2", true)]
    [InlineData("chrome", true)]
    [InlineData("firefox", true)]
    [InlineData("StreetFighter6", false)]
    [InlineData("Athlon.Agent.App", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void PreferStayBackground_MatchesBrowsers(string? process, bool expected) =>
        Assert.Equal(expected, ComputerUseBackgroundApps.PreferStayBackground(process));

    [Fact]
    public void HideMonitorDuringCapture_DefaultsOff() =>
        Assert.False(new ComputerUseSettings().HideMonitorDuringCapture);
}
