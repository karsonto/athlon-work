using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Guards the settings that decide whether Computer Use tells the truth about what it captured and
/// where the input goes. Both defaults are the safe choice; flipping them must never happen by
/// accident, because the fallback reintroduces exactly the bug the run hit.
/// </summary>
public sealed class ComputerUseBackgroundInputPreferenceTests
{
    [Fact]
    public void PreferBackgroundInput_DefaultsToTrue()
    {
        Assert.True(new ComputerUseSettings().PreferBackgroundInput);
    }

    [Fact]
    public void BlockSystemInput_DefaultsToFalse_AndStillHidesWhenBlocked()
    {
        Assert.False(new ComputerUseSettings().BlockSystemInput);
        Assert.True(ComputerUseDisturbancePolicy.AdvertisesSystemInput(blockSystemInput: false));
        Assert.False(ComputerUseDisturbancePolicy.AdvertisesSystemInput(blockSystemInput: true));
    }

    [Fact]
    public void AllowDesktopFallback_DefaultsToFalse()
    {
        // True would mean a covered window silently reports the agent's own pixels as the target.
        Assert.False(new ComputerUseSettings().AllowDesktopFallbackForWindowTargets);
    }

    [Fact]
    public void UiaCallTimeout_IsLargeEnoughForWebViewShells()
    {
        // The failing read asked for 400 nodes and gave up after five seconds.
        Assert.True(new ComputerUseSettings().UiaCallTimeoutMs >= 15000);
    }

    [Fact]
    public void SkipScreenshotForKeyboardActions_DefaultsToFalse()
    {
        // Skipping the frame hid a silent failure: the action reported success while the composer
        // stayed empty, and the model had no picture with which to notice.
        Assert.False(new ComputerUseSettings().SkipScreenshotForKeyboardActions);
    }
}
