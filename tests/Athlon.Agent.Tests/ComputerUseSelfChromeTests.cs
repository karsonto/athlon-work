using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Guards recognition of Athlon's own Computer Use floating UI so getApp/getState stop treating the
/// mode name as a target application.
/// </summary>
public sealed class ComputerUseSelfChromeTests
{
    [Theory]
    [InlineData("Computer Use", "Athlon.Agent.App", true)]
    [InlineData("computer use", "Athlon.Agent.App", true)]
    [InlineData("Computer Use", null, true)]
    [InlineData("Computer Use", "", true)]
    [InlineData("Computer Use", "StreetFighter6", true)]
    [InlineData("灵枢", "Athlon.Agent.App", true)]
    [InlineData("Street Fighter 6", "StreetFighter6", false)]
    [InlineData(null, "Athlon.Agent.App", true)]
    [InlineData("Steam", "steam", false)]
    public void IsTarget_RecognizesAthlonHostAndComputerUseTitle(string? title, string? process, bool expected) =>
        Assert.Equal(expected, ComputerUseSelfChrome.IsTarget(title, process));

    [Fact]
    public void Rejection_IsActionableAndNotRetryable()
    {
        Assert.False(ComputerUseErrorCodes.IsRetryable(ComputerUseErrorCodes.SelfChromeTargeted));
        Assert.Contains("listWindows", ComputerUseSelfChrome.RejectionHint, StringComparison.Ordinal);
        Assert.Contains("Computer Use", ComputerUseSelfChrome.RejectionMessage, StringComparison.Ordinal);
    }
}
