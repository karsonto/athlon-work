using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the split between capturing pixels and reading the accessibility tree.
///
/// The bug: both happened in one bounded call, so a slow UIA provider threw away the screenshot as
/// well. The model then had neither a picture nor a tree, retried blindly, and the run stalled on
/// "the input box has focus but is still empty". They are independent capabilities — a frame the
/// model can look at, plus an explicit note that the tree is missing, is strictly more useful than
/// an error containing nothing.
/// </summary>
public sealed class ComputerUseCaptureDecouplingTests
{
    [Fact]
    public void EmptyTree_IsStillAValidPayload()
    {
        // The decoupled path returns an empty tree plus an error code instead of throwing.
        var observation = new ComputerUseObservation(
            "frame_1",
            Screenshot: null,
            Left: -1537,
            Top: 41,
            Width: 1353,
            Height: 915,
            DpiScale: 1,
            CursorX: 0,
            CursorY: 0,
            ForegroundWindowTitle: "工银e办公",
            ForegroundProcessName: "工银e办公",
            UiTreeJson: "[]",
            ImageWidth: 1353,
            ImageHeight: 915,
            UiTreeError: "uia_timeout");

        Assert.Equal("[]", observation.UiTreeJson);
        Assert.Equal("uia_timeout", observation.UiTreeError);
        // Geometry survives, so a pixel-based action remains possible.
        Assert.Equal(1353, observation.ImageWidth);
        Assert.Equal(915, observation.ImageHeight);
    }

    [Fact]
    public void TreeError_DoesNotImplyPartial()
    {
        // A read that failed outright and a read that stopped early are different facts; a caller
        // retries the first and widens the second.
        var failed = new ComputerUseObservation(
            "f", null, 0, 0, 10, 10, 1, 0, 0, "t", "p", "[]", UiTreeError: "uia_timeout");
        var partial = new ComputerUseObservation(
            "f", null, 0, 0, 10, 10, 1, 0, 0, "t", "p", "[{}]", UiTreePartial: true);

        Assert.NotNull(failed.UiTreeError);
        Assert.False(failed.UiTreePartial);
        Assert.Null(partial.UiTreeError);
        Assert.True(partial.UiTreePartial);
    }

    [Fact]
    public void UiCaptureResult_CarriesPartialIndependentlyOfContent()
    {
        var result = new ComputerUseUiCaptureResult(
            "token",
            "[{\"element_id\":\"ui_1\"}]",
            new[] { "ui_1" },
            "工银e办公",
            "工银e办公",
            123,
            Partial: true);

        // Rows that did come back stay usable even when the walk stopped early.
        Assert.Single(result.ElementIds);
        Assert.True(result.Partial);
    }
}
