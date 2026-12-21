using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the guidance attached to a failed window capture.
///
/// The bug: every capture failure produced the same sentence — "raise or un-minimize the window, or
/// capture the monitor instead" — while the helper had already said exactly what went wrong. A model
/// told "could not render" with no distinguishing detail reissued the same arguments; session logs
/// show identical input fingerprints retried until the run gave up. Each cause needs a different next
/// step, and each next step has to be an action rather than a restatement of the problem.
/// </summary>
public sealed class ComputerUseWindowCaptureFailureTests
{
    [Theory]
    [InlineData("The window is minimized and cannot be captured.", ComputerUseWindowCaptureCause.Minimized)]
    [InlineData("The window was minimized during capture.", ComputerUseWindowCaptureCause.Minimized)]
    [InlineData("The window has no usable size.", ComputerUseWindowCaptureCause.EmptyFrame)]
    [InlineData("The window has no usable capture size.", ComputerUseWindowCaptureCause.EmptyFrame)]
    [InlineData("the window returned no pixels", ComputerUseWindowCaptureCause.EmptyFrame)]
    [InlineData("the helper returned no image data", ComputerUseWindowCaptureCause.EmptyFrame)]
    [InlineData("No capture frame arrived before the deadline.", ComputerUseWindowCaptureCause.NoFrameArrived)]
    [InlineData(
        "Window capture failed (graphics-capture: unsupported on this system; print-window: refused).",
        ComputerUseWindowCaptureCause.Unsupported)]
    [InlineData("something else entirely", ComputerUseWindowCaptureCause.Unknown)]
    [InlineData(null, ComputerUseWindowCaptureCause.Unknown)]
    public void Classify_NamesTheCause(string? reason, ComputerUseWindowCaptureCause expected)
    {
        Assert.Equal(expected, ComputerUseWindowCaptureFailure.Classify(reason));
    }

    [Fact]
    public void Minimized_SaysRestoringIsRequired()
    {
        var description = ComputerUseWindowCaptureFailure.Describe(
            "工银e办公",
            ComputerUseWindowCaptureCause.Minimized);

        // The window name is echoed so a model juggling several targets knows which one to restore.
        Assert.Contains("工银e办公", description);
        Assert.Contains("minimized", description);
        Assert.Contains("Restore", description);
    }

    [Theory]
    [InlineData(ComputerUseWindowCaptureCause.Minimized)]
    [InlineData(ComputerUseWindowCaptureCause.EmptyFrame)]
    [InlineData(ComputerUseWindowCaptureCause.NoFrameArrived)]
    [InlineData(ComputerUseWindowCaptureCause.Unsupported)]
    [InlineData(ComputerUseWindowCaptureCause.Unknown)]
    public void EveryCause_OffersAnActionInsteadOfAMessage(ComputerUseWindowCaptureCause cause)
    {
        var description = ComputerUseWindowCaptureFailure.Describe("target", cause);

        // A retryable dead end is what the logs show; each branch must name something to change.
        Assert.True(
            description.Contains("Capture the monitor", StringComparison.OrdinalIgnoreCase)
            || description.Contains("Restore", StringComparison.OrdinalIgnoreCase)
            || description.Contains("retry", StringComparison.OrdinalIgnoreCase)
            || description.Contains("observe again", StringComparison.OrdinalIgnoreCase),
            $"no actionable next step for {cause}: {description}");
    }

    [Fact]
    public void DistinctCauses_DoNotShareOneMessage()
    {
        // The original defect in one assertion: a minimized window and a missing composited frame
        // are different situations, so the guidance must not collapse into the same text.
        var minimized = ComputerUseWindowCaptureFailure.Describe(
            "target",
            ComputerUseWindowCaptureCause.Minimized);
        var noFrame = ComputerUseWindowCaptureFailure.Describe(
            "target",
            ComputerUseWindowCaptureCause.NoFrameArrived);

        Assert.NotEqual(minimized, noFrame);
    }

    [Fact]
    public void UnknownFailure_StillMentionsTheOptInFallback()
    {
        var description = ComputerUseWindowCaptureFailure.Describe(
            "target",
            ComputerUseWindowCaptureCause.Unknown);

        // The escape hatch stays discoverable, but it is not the first thing offered.
        Assert.Contains("AllowDesktopFallbackForWindowTargets", description);
    }
}
