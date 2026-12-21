using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the accessibility-read budget rule.
///
/// The bug it locks down: the host scaled its wait with the requested node count (2000 nodes × 40 ms
/// = 80 s) while the helper backend gave up at its own ceiling. The host therefore spent most of its
/// window waiting for an answer that had already been abandoned, and real sessions recorded single
/// observations taking 22-40 seconds in which every inner round trip had timed out long before. The
/// frame the run still needed expired during that idle wait, which is where the 0 ms stale_frame
/// cascades came from — a slow call is invisible in a failure tally, but it is what causes the
/// failures.
/// </summary>
public sealed class ComputerUseUiaBudgetTests
{
    [Fact]
    public void TimeoutFor_NeverExceedsTheCallCeiling()
    {
        // The whole point: a big request may not buy more wall time than the backend will wait.
        const int ceiling = 15_000;

        Assert.Equal(ceiling, ComputerUseUiaBudget.TimeoutFor(2000, ceiling));
        Assert.Equal(ceiling, ComputerUseUiaBudget.TimeoutFor(100_000, ceiling));
    }

    [Fact]
    public void TimeoutFor_SmallReadsStillGetTheBaseBudget()
    {
        // A 40-node native tree finishes instantly; it must not be squeezed below the base timeout
        // just because the node count is small.
        const int ceiling = 15_000;

        Assert.Equal(ceiling, ComputerUseUiaBudget.TimeoutFor(1, ceiling));
        Assert.Equal(ceiling, ComputerUseUiaBudget.TimeoutFor(40, ceiling));
    }

    [Fact]
    public void TimeoutFor_FallsBackToFiveSecondsWhenUnset()
    {
        // UiaCallTimeoutMs <= 0 means "use the default", not "no timeout".
        Assert.Equal(5000, ComputerUseUiaBudget.TimeoutFor(10, 0));
        Assert.Equal(5000, ComputerUseUiaBudget.TimeoutFor(10, -1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    [InlineData(400)]
    [InlineData(2000)]
    [InlineData(50_000)]
    public void TimeoutFor_IsAlwaysBoundedByTheCeiling(int requestedNodes)
    {
        const int ceiling = 15_000;
        var timeout = ComputerUseUiaBudget.TimeoutFor(requestedNodes, ceiling);

        Assert.True(timeout > 0);
        Assert.True(
            timeout <= ceiling,
            $"budget {timeout}ms exceeds the {ceiling}ms the backend actually waits");
    }
}
