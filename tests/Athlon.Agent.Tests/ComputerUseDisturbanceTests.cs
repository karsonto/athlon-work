using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the four-level disturbance model and the gate that keeps system input off by default.
///
/// The defect this guards against is visible in session logs: a run repeatedly activated a window
/// (Level 2) and eventually fought the user for the real pointer, because nothing classified the
/// action or refused the disruptive route. Level 4 — accessibility actions and posted window input —
/// must be where every action starts, and Level 1 must be unreachable while the setting is on.
/// </summary>
public sealed class ComputerUseDisturbanceTests
{
    [Theory]
    [InlineData("activate", ComputerUseDisturbanceLevel.Level2Activate)]
    [InlineData("show", ComputerUseDisturbanceLevel.Level3Show)]
    [InlineData("getState", ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    [InlineData("click", ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    [InlineData("backgroundClick", ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    [InlineData("invoke", ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    [InlineData(null, ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    public void ForMethod_OnlyEscalationMethodsLeaveLevel4(string? method, ComputerUseDisturbanceLevel expected)
    {
        Assert.Equal(expected, ComputerUseDisturbancePolicy.ForMethod(method));
    }

    [Fact]
    public void ForInteraction_SystemInputIsAlwaysLevel1()
    {
        // Requesting the system queue must classify as Level 1 regardless of the action shape, or the
        // audit trail would record a softer level than the operation actually ran at.
        Assert.Equal(
            ComputerUseDisturbanceLevel.Level1SystemInput,
            ComputerUseDisturbancePolicy.ForInteraction(useSystemInput: true));

        Assert.Equal(
            ComputerUseDisturbanceLevel.Level4WindowTargeted,
            ComputerUseDisturbancePolicy.ForInteraction(useSystemInput: false));
    }

    [Fact]
    public void IsAllowed_BlocksOnlyLevel1()
    {
        // Levels 2 and 3 stay available: the gate is about the physical mouse/keyboard, not about
        // the caller escalating deliberately after a lower level was refused.
        Assert.False(ComputerUseDisturbancePolicy.IsAllowed(
            ComputerUseDisturbanceLevel.Level1SystemInput,
            blockSystemInput: true));

        foreach (var level in new[]
                 {
                     ComputerUseDisturbanceLevel.Level2Activate,
                     ComputerUseDisturbanceLevel.Level3Show,
                     ComputerUseDisturbanceLevel.Level4WindowTargeted
                 })
        {
            Assert.True(ComputerUseDisturbancePolicy.IsAllowed(level, blockSystemInput: true));
            Assert.True(ComputerUseDisturbancePolicy.IsAllowed(level, blockSystemInput: false));
        }
    }

    [Fact]
    public void IsAllowed_AdmitsLevel1OnceSystemInputIsEnabled()
    {
        Assert.True(ComputerUseDisturbancePolicy.IsAllowed(
            ComputerUseDisturbanceLevel.Level1SystemInput,
            blockSystemInput: false));
    }

    [Fact]
    public void AdvertisesSystemInput_MirrorsTheSetting()
    {
        // The schema wrapper is the whole point: a visible parameter is one the model will try.
        Assert.False(ComputerUseDisturbancePolicy.AdvertisesSystemInput(blockSystemInput: true));
        Assert.True(ComputerUseDisturbancePolicy.AdvertisesSystemInput(blockSystemInput: false));
    }

    [Fact]
    public void BlockSystemInput_DefaultsToFalse_ForFullDesktopControl()
    {
        // Full desktop control (Steam / CEF / games) needs Level 1 available by default; users who
        // want the old lockdown turn BlockSystemInput back on in settings.
        Assert.False(new ComputerUseSettings().BlockSystemInput);
        Assert.True(new ComputerUseSettings().AutoEscalateUnchangedBackground);
    }

    [Fact]
    public void RetryOrder_StartsAtTheLeastDisruptiveAndRises()
    {
        var order = ComputerUseDisturbancePolicy.RetryOrder;

        Assert.Equal(ComputerUseDisturbanceLevel.Level4WindowTargeted, order[0]);
        Assert.Equal(ComputerUseDisturbanceLevel.Level1SystemInput, order[^1]);

        // Descending by level value means ascending disruption, which is the order a caller must walk.
        for (var i = 1; i < order.Count; i++)
        {
            Assert.True(
                (int)order[i] < (int)order[i - 1],
                $"retry order must escalate: {order[i - 1]} came before {order[i]}");
        }
    }

    [Theory]
    [InlineData(ComputerUseDisturbanceLevel.Level1SystemInput, "system_input")]
    [InlineData(ComputerUseDisturbanceLevel.Level2Activate, "activate")]
    [InlineData(ComputerUseDisturbanceLevel.Level3Show, "show")]
    [InlineData(ComputerUseDisturbanceLevel.Level4WindowTargeted, "window_targeted")]
    public void ToWireValue_IsStable(ComputerUseDisturbanceLevel level, string expected)
    {
        Assert.Equal(expected, ComputerUseDisturbancePolicy.ToWireValue(level));
    }
}
