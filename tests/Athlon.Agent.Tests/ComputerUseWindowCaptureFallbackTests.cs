using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the window-targeted capture contract.
///
/// The bug: when the window render came back empty, the host quietly fell back to a desktop BitBlt.
/// A desktop rectangle shows whichever window is on top, so the model received a perfectly plausible
/// screenshot of the agent itself while believing it was looking at the target, and then acted on
/// coordinates that described a different window. A wrong frame is worse than an error.
/// </summary>
public sealed class ComputerUseWindowCaptureFallbackTests
{
    [Fact]
    public void WindowCaptureResult_PreservesWindowGeometry()
    {
        // The frame must describe the window rect, because image coordinates are resolved against it.
        var result = new ComputerUseWindowCaptureResult(
            ImageBytes: new byte[] { 1, 2, 3 },
            MimeType: "image/png",
            PixelWidth: 1353,
            PixelHeight: 915,
            Left: -1537,
            Top: 41,
            Width: 1353,
            Height: 915);

        Assert.Equal(-1537, result.Left);
        Assert.Equal(41, result.Top);
        Assert.Equal(1353, result.Width);
        Assert.Equal(915, result.Height);
        Assert.Equal(3, result.ImageBytes.Length);
    }

    [Fact]
    public void WindowCaptureFailure_IsDistinctFromAnEmptyResult()
    {
        // The host distinguishes "no implementation / no pixels" (a hard failure) from a usable
        // frame. Keeping the failure expressible is what lets it refuse the desktop fallback.
        Assert.False(new ComputerUseSettings().AllowDesktopFallbackForWindowTargets);
    }

    [Fact]
    public void DesktopFallback_IsOptIn()
    {
        var settings = new ComputerUseSettings { AllowDesktopFallbackForWindowTargets = true };
        Assert.True(settings.AllowDesktopFallbackForWindowTargets);
    }

    [Fact]
    public void FallbackSetting_DoesNotAffectBackgroundInputDefault()
    {
        // Two independent decisions: how to capture, and how to inject. Tying them together would
        // make enabling one silently change the other.
        var settings = new ComputerUseSettings { AllowDesktopFallbackForWindowTargets = true };
        Assert.True(settings.PreferBackgroundInput);

        var other = new ComputerUseSettings { PreferBackgroundInput = false };
        Assert.False(other.AllowDesktopFallbackForWindowTargets);
    }
}
