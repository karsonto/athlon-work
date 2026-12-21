using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the stable Computer Use error codes and the retryable/terminal split.
///
/// The defect: every capture failure surfaced as one code, so a minimized window, a helper built from
/// another revision and a genuinely absent frame were indistinguishable. The model answered all three
/// the same way — observe again and retry — which no amount of retrying could fix. Codes now say which
/// situation it is, and <see cref="ComputerUseErrorCodes.IsRetryable"/> says whether retrying is even
/// the right response.
/// </summary>
public sealed class ComputerUseErrorCodesTests
{
    [Fact]
    public void Retryable_AreTheOnesAFreshObservationCanFix()
    {
        foreach (var code in new[]
                 {
                     ComputerUseErrorCodes.StaleFrame,
                     ComputerUseErrorCodes.StaleTarget,
                     ComputerUseErrorCodes.WindowChanged,
                     ComputerUseErrorCodes.ScreenshotRequired,
                     ComputerUseErrorCodes.UiaTimeout,
                     ComputerUseErrorCodes.ElementGone
                 })
        {
            Assert.True(ComputerUseErrorCodes.IsRetryable(code), $"{code} should be retryable");
        }
    }

    [Fact]
    public void TerminalConditions_AreNotRetryable()
    {
        // Retrying cannot fix any of these: the window must be restored, the app approved, the helper
        // rebuilt, or the setting changed. Treating them as retryable is what loops a run.
        foreach (var code in new[]
                 {
                     ComputerUseErrorCodes.WindowMinimized,
                     ComputerUseErrorCodes.WindowCaptureUnavailable,
                     ComputerUseErrorCodes.WindowNotFound,
                     ComputerUseErrorCodes.SelfChromeTargeted,
                     ComputerUseErrorCodes.SystemInputBlocked,
                     ComputerUseErrorCodes.ConfirmationRequired,
                     ComputerUseErrorCodes.AppAccessDenied,
                     ComputerUseErrorCodes.InvalidArgs
                 })
        {
            Assert.False(ComputerUseErrorCodes.IsRetryable(code), $"{code} must not be retryable");
        }
    }

    [Fact]
    public void IsRetryable_TreatsUnknownAndNullAsNotRetryable()
    {
        // An unrecognised code means "nobody classified this"; retrying would be a guess.
        Assert.False(ComputerUseErrorCodes.IsRetryable(null));
        Assert.False(ComputerUseErrorCodes.IsRetryable(string.Empty));
        Assert.False(ComputerUseErrorCodes.IsRetryable("something_new"));
    }

    [Fact]
    public void Codes_AreDistinctNonEmptyWireValues()
    {
        var codes = new[]
        {
            ComputerUseErrorCodes.WindowNotFound,
            ComputerUseErrorCodes.SelfChromeTargeted,
            ComputerUseErrorCodes.WindowMinimized,
            ComputerUseErrorCodes.WindowCaptureUnavailable,
            ComputerUseErrorCodes.StaleFrame,
            ComputerUseErrorCodes.StaleTarget,
            ComputerUseErrorCodes.ConfirmationRequired,
            ComputerUseErrorCodes.WindowChanged,
            ComputerUseErrorCodes.ScreenshotRequired,
            ComputerUseErrorCodes.CoordinateSpaceChanged,
            ComputerUseErrorCodes.UnknownElement,
            ComputerUseErrorCodes.SystemInputBlocked,
            ComputerUseErrorCodes.AppAccessDenied,
            ComputerUseErrorCodes.InvalidArgs,
            ComputerUseErrorCodes.UiaTimeout,
            ComputerUseErrorCodes.ElementGone
        };

        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.False(string.IsNullOrWhiteSpace(code)));
    }

    [Theory]
    [InlineData("The window is minimized and cannot be captured.", ComputerUseWindowCaptureCause.Minimized)]
    [InlineData("the window returned no pixels; helper.unknown_method: `captureWindow` is not handled "
        + "by this helper", ComputerUseWindowCaptureCause.HelperProtocolMismatch)]
    public void CaptureFailures_ClassifyIntoSeparateCodes(string reason, ComputerUseWindowCaptureCause expected)
    {
        // A minimized window and a version mismatch must not share a code: the first is fixed by
        // Level 3 `show`, the second only by rebuilding the helper.
        Assert.Equal(expected, ComputerUseWindowCaptureFailure.Classify(reason));
        Assert.NotEqual(
            ComputerUseWindowCaptureCause.Minimized,
            ComputerUseWindowCaptureCause.HelperProtocolMismatch);
    }

    [Fact]
    public void HelperProtocolMismatch_WinsOverTheEmptyFramePhrase()
    {
        // The helper wraps real failures in "the window returned no pixels", which the EmptyFrame rule
        // also matches. A mismatch reported as "mid-restore, wait and retry" is the exact dead end the
        // logs show, so the more specific cause has to be classified first.
        const string wrapper =
            "the window returned no pixels; helper.unknown_method: `captureWindow` is not handled by this helper.";

        Assert.Equal(
            ComputerUseWindowCaptureCause.HelperProtocolMismatch,
            ComputerUseWindowCaptureFailure.Classify(wrapper));
    }
}
