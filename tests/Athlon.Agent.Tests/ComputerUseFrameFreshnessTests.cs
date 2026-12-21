using Athlon.Agent.App.Services.ComputerUse;

namespace Athlon.Agent.Tests;

public sealed class ComputerUseFrameFreshnessTests
{
    [Fact]
    public void IsWithinAge_AllowsTwoMinutes()
    {
        var created = DateTimeOffset.Parse("2026-08-11T12:00:00Z");
        Assert.True(ComputerUseFrameFreshness.IsWithinAge(
            created,
            created.AddMinutes(2)));
        Assert.False(ComputerUseFrameFreshness.IsWithinAge(
            created,
            created.AddMinutes(2).AddSeconds(1)));
    }

    [Fact]
    public void MatchesMonitor_RequiresExactBounds()
    {
        Assert.True(ComputerUseFrameFreshness.MatchesMonitor(0, 0, 1920, 1080, 0, 0, 1920, 1080));
        Assert.False(ComputerUseFrameFreshness.MatchesMonitor(0, 0, 1920, 1080, 1920, 0, 1920, 1080));
    }

    [Fact]
    public void MatchesForegroundProcess_IgnoresCase_AndDoesNotRequireTitle()
    {
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundProcess("explorer", "Explorer"));
        Assert.False(ComputerUseFrameFreshness.MatchesForegroundProcess("explorer", "chrome"));
    }

    [Fact]
    public void MatchesForegroundWindow_RequiresSameHandleWhenAvailable()
    {
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(123, 123, "chrome", "Chrome"));
        Assert.False(ComputerUseFrameFreshness.MatchesForegroundWindow(123, 456, "chrome", "chrome"));
        Assert.False(ComputerUseFrameFreshness.MatchesForegroundWindow(123, 123, "chrome", "explorer"));
    }

    [Fact]
    public void MatchesForegroundWindow_FallsBackToProcessWhenHandleUnavailable()
    {
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 456, "chrome", "Chrome"));
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(123, 0, "chrome", "Chrome"));
    }

    [Fact]
    public void MatchesForegroundWindow_TreatsUnobservedForegroundAsNoChange()
    {
        // An observation that recorded no foreground window (handle 0, no process) has nothing to
        // contradict. Rejecting the action there is what turned an ordinary click into "the foreground
        // window changed since observation": the frame was taken while the desktop was in front, the
        // target was then brought forward, and every click failed a comparison with no evidence.
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 0, string.Empty, string.Empty));
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 0, null, null));
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 456, null, "工银e办公"));
        Assert.True(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 0, "   ", "chrome"));
    }

    [Fact]
    public void MatchesForegroundWindow_StillRejectsTwoDisagreeingIdentities()
    {
        // The gate keeps doing its job whenever there is something real to compare.
        Assert.False(ComputerUseFrameFreshness.MatchesForegroundWindow(123, 456, "chrome", "explorer"));
        Assert.False(ComputerUseFrameFreshness.MatchesForegroundWindow(0, 456, "chrome", "explorer"));
    }

    [Fact]
    public void ContainsPoint_UsesHalfOpenMonitorBounds()
    {
        Assert.True(ComputerUseFrameFreshness.ContainsPoint(0, 0, 100, 100, 0, 0));
        Assert.True(ComputerUseFrameFreshness.ContainsPoint(0, 0, 100, 100, 99, 99));
        Assert.False(ComputerUseFrameFreshness.ContainsPoint(0, 0, 100, 100, 100, 50));
        Assert.False(ComputerUseFrameFreshness.ContainsPoint(0, 0, 100, 100, -1, 10));
    }

    [Fact]
    public void RequiresCursorRelativeGates_OnlyForUntargetedFrames()
    {
        // Cursor-relative frames still verify the monitor and foreground window did not change.
        Assert.True(ComputerUseFrameFreshness.RequiresCursorRelativeGates(false));
        // Targeted frames point elsewhere by design, so those gates would always fail.
        Assert.False(ComputerUseFrameFreshness.RequiresCursorRelativeGates(true));
    }
}
