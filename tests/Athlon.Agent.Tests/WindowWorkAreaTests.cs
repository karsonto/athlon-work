using System.Windows;
using Athlon.Agent.App.Behaviors;

namespace Athlon.Agent.Tests;

public sealed class WindowWorkAreaTests
{
    [Fact]
    public void ComputeFit_ClampsMinHeightWhenWorkAreaIsShorterThanPreferred()
    {
        // 1080p @ 150% with a ~40px taskbar ≈ 680 DIP work height.
        var work = new Rect(0, 0, 1280, 680);

        var fit = WindowWorkArea.ComputeFit(
            work,
            margin: 8,
            minWidth: 1100,
            minHeight: 720,
            width: 1366,
            height: 768,
            left: double.NaN,
            top: double.NaN);

        Assert.Equal(664, fit.MinHeight); // 680 - 16
        Assert.Equal(664, fit.Height);
        Assert.True(fit.Top + fit.Height <= work.Bottom - 8 + 0.001);
        Assert.True(fit.Top >= work.Top + 8 - 0.001);
    }

    [Fact]
    public void ComputeFit_ClampsMinWidthAndKeepsWindowInsideWorkArea()
    {
        var work = new Rect(100, 50, 900, 700);

        var fit = WindowWorkArea.ComputeFit(
            work,
            margin: 8,
            minWidth: 1100,
            minHeight: 720,
            width: 1366,
            height: 768,
            left: 0,
            top: 0);

        Assert.Equal(884, fit.MinWidth); // 900 - 16
        Assert.Equal(684, fit.MinHeight); // 700 - 16
        Assert.Equal(fit.MinWidth, fit.Width);
        Assert.Equal(fit.MinHeight, fit.Height);
        Assert.True(fit.Left >= work.Left + 8 - 0.001);
        Assert.True(fit.Top >= work.Top + 8 - 0.001);
        Assert.True(fit.Left + fit.Width <= work.Right - 8 + 0.001);
        Assert.True(fit.Top + fit.Height <= work.Bottom - 8 + 0.001);
    }

    [Fact]
    public void ComputeFit_PreservesPreferredSizeWhenWorkAreaIsLarge()
    {
        var work = new Rect(0, 0, 1920, 1200);

        var fit = WindowWorkArea.ComputeFit(
            work,
            margin: 8,
            minWidth: 1100,
            minHeight: 720,
            width: 1366,
            height: 768,
            left: double.NaN,
            top: double.NaN);

        Assert.Equal(1100, fit.MinWidth);
        Assert.Equal(720, fit.MinHeight);
        Assert.Equal(1366, fit.Width);
        Assert.Equal(768, fit.Height);
        Assert.Equal((1920 - 1366) / 2.0, fit.Left);
        Assert.Equal((1200 - 768) / 2.0, fit.Top);
    }
}
