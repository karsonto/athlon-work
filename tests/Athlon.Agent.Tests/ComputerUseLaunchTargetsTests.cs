using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Launch targets let Computer Use open apps without SendInput / taskbar clicks.
/// </summary>
public sealed class ComputerUseLaunchTargetsTests
{
    [Theory]
    [InlineData("edge", "msedge", "msedge")]
    [InlineData("Microsoft Edge", "msedge", "msedge")]
    [InlineData("msedge", "msedge", "msedge")]
    [InlineData("chrome", "chrome", "chrome")]
    [InlineData("notepad", "notepad", "notepad")]
    public void TryResolve_KnownAliases(string request, string fileName, string processHint)
    {
        Assert.True(ComputerUseLaunchTargets.TryResolve(
            request,
            out var resolved,
            out var args,
            out var hint,
            out var forceNewWindow));
        Assert.Equal(fileName, resolved);
        Assert.Equal(processHint, hint);
        if (processHint is "msedge" or "chrome")
        {
            Assert.True(forceNewWindow);
            Assert.Equal(ComputerUseLaunchTargets.ChromiumNewWindowArgs, args);
        }
    }

    [Fact]
    public void TryResolve_FullPath()
    {
        Assert.True(ComputerUseLaunchTargets.TryResolve(
            @"C:\Program Files\Foo\bar.exe",
            out var fileName,
            out _,
            out var hint));
        Assert.Equal(@"C:\Program Files\Foo\bar.exe", fileName);
        Assert.Equal("bar", hint);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("some unknown app name with spaces")]
    public void TryResolve_RejectsEmptyAndAmbiguous(string request) =>
        Assert.False(ComputerUseLaunchTargets.TryResolve(request, out _, out _, out _));

    [Fact]
    public void TryResolveKnownAlias_Steam_DoesNotTreatArbitraryTitlesAsAliases()
    {
        Assert.True(ComputerUseLaunchTargets.TryResolveKnownAlias("steam", out _, out _, out var hint));
        Assert.Equal("steam", hint);
        Assert.False(ComputerUseLaunchTargets.TryResolveKnownAlias("灵枢", out _, out _, out _));
        Assert.False(ComputerUseLaunchTargets.TryResolveKnownAlias("Street Fighter 6", out _, out _, out _));
        // Bare PATH tokens are not known aliases — that distinction is what keeps getApp matching.
        Assert.False(ComputerUseLaunchTargets.TryResolveKnownAlias("totally-unknown-bin", out _, out _, out _));
        Assert.True(ComputerUseLaunchTargets.TryResolve("totally-unknown-bin", out _, out _, out _));
    }

    [Fact]
    public void RequiresMainProcessMatch_OnlyChromium()
    {
        Assert.True(ComputerUseLaunchTargets.RequiresMainProcessMatch("msedge"));
        Assert.True(ComputerUseLaunchTargets.RequiresMainProcessMatch("chrome"));
        Assert.False(ComputerUseLaunchTargets.RequiresMainProcessMatch("steam"));
        Assert.False(ComputerUseLaunchTargets.RequiresMainProcessMatch("notepad"));
    }

    [Theory]
    [InlineData("msedge", "msedge", true)]
    [InlineData("msedge.exe", "msedge", true)]
    [InlineData("msedgewebview2", "msedge", false)]
    [InlineData("msedgewebview2", "edge", false)]
    [InlineData("chrome", "chrome", true)]
    [InlineData(null, "msedge", false)]
    public void IsMainProcess_RejectsWebViewHosts(string? process, string hint, bool expected) =>
        Assert.Equal(expected, ComputerUseLaunchTargets.IsMainProcess(process, hint));
}
