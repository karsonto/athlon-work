using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the parts of the coordinate-space contract that decide whether a frame can be acted on.
///
/// The bug these guard against was silent: an observation of a window reported that window's
/// rectangle, the frame after the click reported the whole desktop, and the model kept using image
/// coordinates it already had. Nothing threw, so the run clicked into another window and reported
/// success. Naming the space and refusing mismatched reuse is what makes that impossible.
/// </summary>
public sealed class ComputerUseCoordinateSpaceTests
{
    [Fact]
    public void Describe_WithoutTarget_IsMonitorPixels()
    {
        Assert.Equal(ComputerUseCoordinateSpaces.MonitorPixels, ComputerUseCoordinateSpaces.Describe(null));
    }

    [Fact]
    public void Describe_WindowTarget_IsWindowPixels()
    {
        var target = new ComputerUseObserveTarget(WindowTitle: "工银e办公", WindowProcessName: "工银e办公");
        Assert.Equal(ComputerUseCoordinateSpaces.WindowPixels, ComputerUseCoordinateSpaces.Describe(target));
    }

    [Fact]
    public void Describe_MonitorIndexTarget_IsMonitorPixels()
    {
        var target = new ComputerUseObserveTarget(MonitorIndex: 1);
        Assert.Equal(ComputerUseCoordinateSpaces.MonitorPixels, ComputerUseCoordinateSpaces.Describe(target));
    }

    [Fact]
    public void Describe_EmptyWindowTitle_FallsBackToMonitorPixels()
    {
        // A target object with no usable window title must not claim window pixels: the capture path
        // treats it as a monitor capture, so the reported space has to agree.
        var target = new ComputerUseObserveTarget(WindowTitle: string.Empty);
        Assert.Equal(ComputerUseCoordinateSpaces.MonitorPixels, ComputerUseCoordinateSpaces.Describe(target));
    }

    [Fact]
    public void Describe_WindowHandleOnly_IsWindowPixels()
    {
        // Handle alone names a window; reporting monitor-pixels here would let post-action frames
        // look compatible while coordinates still describe the window rect.
        var target = new ComputerUseObserveTarget(WindowHandle: 0x1234);
        Assert.True(target.TargetsWindow);
        Assert.Equal(ComputerUseCoordinateSpaces.WindowPixels, ComputerUseCoordinateSpaces.Describe(target));
    }

    [Fact]
    public void IsCompatible_SameSpace_IsTrue()
    {
        Assert.True(ComputerUseCoordinateSpaces.IsCompatible(
            ComputerUseCoordinateSpaces.WindowPixels,
            ComputerUseCoordinateSpaces.WindowPixels));
    }

    [Fact]
    public void IsCompatible_DifferentSpace_IsFalse()
    {
        // This is the exact transition that shifted every click in the failing run.
        Assert.False(ComputerUseCoordinateSpaces.IsCompatible(
            ComputerUseCoordinateSpaces.WindowPixels,
            ComputerUseCoordinateSpaces.DesktopPixels));

        Assert.False(ComputerUseCoordinateSpaces.IsCompatible(
            ComputerUseCoordinateSpaces.MonitorPixels,
            ComputerUseCoordinateSpaces.WindowPixels));
    }

    [Fact]
    public void IsCompatible_UnknownSpaceOnEitherSide_IsTolerated()
    {
        // Frames captured before the field existed carry null; refusing them would break replay of
        // old sessions for no safety gain.
        Assert.True(ComputerUseCoordinateSpaces.IsCompatible(null, ComputerUseCoordinateSpaces.WindowPixels));
        Assert.True(ComputerUseCoordinateSpaces.IsCompatible(ComputerUseCoordinateSpaces.WindowPixels, null));
        Assert.True(ComputerUseCoordinateSpaces.IsCompatible(null, null));
    }
}
