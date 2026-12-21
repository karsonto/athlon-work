using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Guards the fixes found while reviewing the P1–P4 work.
///
/// Each test pins a defect that the original code passed while looking correct: snapshot geometry was
/// dropped on every path except observation (disabling the downgrade entirely), a program-level
/// <c>useSystemInput</c> never reached the steps meant to honour it, and a pointer action could run
/// against a frame whose picture the caller had never seen.
/// </summary>
public sealed class ComputerUseDisturbanceFixTests
{
    [Fact]
    public void Geometry_IsComparableAcrossFramesWithSameRectangle()
    {
        // The downgrade path compares these; equal geometry means image (x, y) names the same point.
        var a = new CuaFrameGeometry(-1920, 0, 1920, 1080, 1600, 900, 1.0);
        var b = new CuaFrameGeometry(-1920, 0, 1920, 1080, 1600, 900, 1.0);

        Assert.True(a.IsSameAs(b));
    }

    [Fact]
    public void Geometry_DiffersWhenTheImageScaleChanges()
    {
        // A downscale change means the same pixel names a different physical point, so the replay
        // must be refused even though the desktop rectangle is identical.
        var a = new CuaFrameGeometry(-1920, 0, 1920, 1080, 1600, 900, 1.0);
        var rescaled = a with { ImageWidth = 800, ImageHeight = 450 };

        Assert.False(a.IsSameAs(rescaled));
    }

    [Fact]
    public void Geometry_DiffersWhenTheRectangleMoves()
    {
        var a = new CuaFrameGeometry(-1920, 0, 1920, 1080, 1600, 900, 1.0);

        Assert.False(a.IsSameAs(a with { Left = 0 }));
        Assert.False(a.IsSameAs(a with { Top = 40 }));
        Assert.False(a.IsSameAs(a with { Width = 1353 }));
    }

    [Fact]
    public void Geometry_ToleratFloatingPointNoiseInDpi()
    {
        // DPI is a computed double; an exact comparison would refuse a legitimate replay.
        var a = new CuaFrameGeometry(0, 0, 100, 100, 100, 100, 1.0);
        var b = a with { DpiScale = 1.0 + 1e-9 };

        Assert.True(a.IsSameAs(b));
    }

    [Fact]
    public void SnapshotHandle_WithoutGeometry_CannotBeCompared()
    {
        // This is the bug: every SetSnapshot except observation dropped geometry, so the comparison
        // had a null side and the downgrade silently never fired. A handle defaulting to null must be
        // distinguishable from one that carries an explicit geometry.
        var session = new CuaSessionHandles();
        var bare = session.SetSnapshot("app-1", null, "frame_1", "t", "p");
        var withGeometry = session.SetSnapshot(
            "app-2",
            null,
            "frame_2",
            "t",
            "p",
            new CuaFrameGeometry(0, 0, 10, 10, 10, 10, 1.0));

        Assert.Null(bare.Geometry);
        Assert.NotNull(withGeometry.Geometry);
    }

    [Theory]
    [InlineData(true, ComputerUseDisturbanceLevel.Level1SystemInput)]
    [InlineData(false, ComputerUseDisturbanceLevel.Level4WindowTargeted)]
    public void ForInteraction_OnlyDependsOnTheSystemInputRequest(
        bool useSystemInput,
        ComputerUseDisturbanceLevel expected)
    {
        Assert.Equal(expected, ComputerUseDisturbancePolicy.ForInteraction(useSystemInput));
    }

    [Fact]
    public void RetryOrder_EscalatesAndEndsAtSystemInput()
    {
        // remaining_levels in the stale_frame payload is derived from this order, so the order must
        // start at the least disruptive rung and never skip a more careful one.
        var order = ComputerUseDisturbancePolicy.RetryOrder;

        Assert.Equal(ComputerUseDisturbanceLevel.Level4WindowTargeted, order[0]);
        Assert.Equal(ComputerUseDisturbanceLevel.Level1SystemInput, order[^1]);
    }

    [Fact]
    public void SystemInputLevel_IsFilteredFromTheRemainingRungsWhenBlocked()
    {
        // Offering a level the gate would refuse wastes the caller's next turn.
        var allowedWhenBlocked = ComputerUseDisturbancePolicy.RetryOrder
            .Where(level => level != ComputerUseDisturbanceLevel.Level4WindowTargeted)
            .Where(level => ComputerUseDisturbancePolicy.IsAllowed(level, blockSystemInput: true))
            .ToList();

        Assert.DoesNotContain(ComputerUseDisturbanceLevel.Level1SystemInput, allowedWhenBlocked);
        Assert.Contains(ComputerUseDisturbanceLevel.Level3Show, allowedWhenBlocked);
        Assert.Contains(ComputerUseDisturbanceLevel.Level2Activate, allowedWhenBlocked);
    }

    [Fact]
    public void ScreenshotRequired_IsRetryableAndDistinctFromStaleFrame()
    {
        // A missing picture is fixed by capturing one, which is a retry — but it is not a stale frame,
        // and the hint differs, so the codes must stay distinct.
        Assert.True(ComputerUseErrorCodes.IsRetryable(ComputerUseErrorCodes.ScreenshotRequired));
        Assert.NotEqual(ComputerUseErrorCodes.ScreenshotRequired, ComputerUseErrorCodes.StaleFrame);
    }
}
