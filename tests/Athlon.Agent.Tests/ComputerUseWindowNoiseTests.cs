using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

public sealed class ComputerUseWindowNoiseTests
{
    [Theory]
    [InlineData("HintWnd", true)]
    [InlineData("Sogou_TSF_UI", true)]
    [InlineData("Sogou_Foo_Bar", true)]
    [InlineData("QQPinyin_TSF_UI", true)]
    [InlineData("MSCTFIME UI", true)]
    [InlineData("Default IME", true)]
    [InlineData("Microsoft Edge", false)]
    [InlineData("新标签页 - Microsoft Edge", false)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void IsNoiseTitle(string? title, bool expected) =>
        Assert.Equal(expected, ComputerUseWindowNoise.IsNoiseTitle(title));

    [Theory]
    [InlineData(50, 50, true)]
    [InlineData(800, 600, false)]
    [InlineData(0, 0, false)]
    public void IsTinyFrame(int width, int height, bool expected) =>
        Assert.Equal(expected, ComputerUseWindowNoise.IsTinyFrame(width, height));

    [Fact]
    public void ShouldHide_HintWndEvenWhenLarge() =>
        Assert.True(ComputerUseWindowNoise.ShouldHideFromSelection("HintWnd", 400, 400));
}