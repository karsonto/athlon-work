using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Guards the observation bounds the tool schema advertises.
///
/// Ten levels was not enough to reach a control inside a WebView2 shell, so the model kept
/// re-observing a truncated tree and concluded the control did not exist. 25 levels / 2000 nodes
/// matches the reference implementation, and the defaults stay far smaller so an ordinary call does
/// not pay for the ceiling.
/// </summary>
public sealed class ComputerUseUiTreeLimitsTests
{
    [Fact]
    public void MaxTreeDepth_AllowsDeepWebViewShells()
    {
        Assert.Equal(25, ComputerUseObservationLimits.MaxTreeDepth);
    }

    [Fact]
    public void MaxNodes_AllowsLargeDomTrees()
    {
        Assert.Equal(2000, ComputerUseObservationLimits.MaxNodes);
    }

    [Fact]
    public void Defaults_StayBelowTheCeiling()
    {
        // A default that equalled the ceiling would make every ordinary observation expensive.
        Assert.True(ComputerUseSettingsDefaults.DefaultMaxTreeDepth < ComputerUseObservationLimits.MaxTreeDepth);
        Assert.True(ComputerUseSettingsDefaults.DefaultMaxNodes < ComputerUseObservationLimits.MaxNodes);
    }

    [Fact]
    public void Limits_AreOrdered()
    {
        Assert.True(ComputerUseObservationLimits.MinTreeDepth <= ComputerUseSettingsDefaults.DefaultMaxTreeDepth);
        Assert.True(ComputerUseSettingsDefaults.DefaultMaxTreeDepth <= ComputerUseObservationLimits.MaxTreeDepth);
        Assert.True(ComputerUseObservationLimits.MinNodes <= ComputerUseSettingsDefaults.DefaultMaxNodes);
        Assert.True(ComputerUseSettingsDefaults.DefaultMaxNodes <= ComputerUseObservationLimits.MaxNodes);
    }
}
