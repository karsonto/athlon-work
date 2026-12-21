using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the partial-tree contract: a walk that hit its budget, or lost a control mid-read, must
/// say so instead of returning a silently short list.
///
/// The failure this guards against: a WebView2 shell exceeded the node budget, the model received a
/// truncated tree and concluded the control it wanted did not exist — then retried the same read.
/// A <c>partial</c> flag lets the caller distinguish "absent" from "not reached yet".
/// </summary>
public sealed class ComputerUseUiTreePartialTests
{
    [Fact]
    public void CaptureResult_DefaultsToNotPartial()
    {
        var result = new ComputerUseUiCaptureResult(
            "token",
            "[]",
            Array.Empty<string>(),
            "title",
            "process",
            0);

        Assert.False(result.Partial);
    }

    [Fact]
    public void CaptureResult_CarriesPartialFlag()
    {
        var result = new ComputerUseUiCaptureResult(
            "token",
            "[]",
            Array.Empty<string>(),
            "title",
            "process",
            0,
            Partial: true);

        Assert.True(result.Partial);
    }

    [Fact]
    public void Observation_SeparatesTreeErrorFromTheFrame()
    {
        // A tree that could not be read still yields a usable frame; the error travels beside it.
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
            CoordinateSpace: ComputerUseCoordinateSpaces.WindowPixels,
            UiTreeError: "uia_timeout");

        Assert.Equal("uia_timeout", observation.UiTreeError);
        Assert.Equal(ComputerUseCoordinateSpaces.WindowPixels, observation.CoordinateSpace);
        Assert.Equal("[]", observation.UiTreeJson);
        // The frame geometry is still valid, which is the whole point of the split.
        Assert.Equal(1353, observation.Width);
    }

    [Fact]
    public void Observation_CarriesPartialFlag()
    {
        var observation = new ComputerUseObservation(
            "frame_1",
            Screenshot: null,
            Left: 0,
            Top: 0,
            Width: 100,
            Height: 100,
            DpiScale: 1,
            CursorX: 0,
            CursorY: 0,
            ForegroundWindowTitle: "t",
            ForegroundProcessName: "p",
            UiTreeJson: "[{}]",
            UiTreePartial: true);

        Assert.True(observation.UiTreePartial);
        Assert.Null(observation.UiTreeError);
    }
}
