using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Guards the observe-request → capture-target mapping. Dropping hwnd when title/monitor were empty
/// used to BitBlt the cursor monitor and show the topmost surface in the floating preview.
/// </summary>
public sealed class ComputerUseObserveTargetTests
{
    [Fact]
    public void FromRequest_WindowHandleOnly_BuildsWindowTarget()
    {
        var target = ComputerUseObserveTarget.FromRequest(
            new ComputerUseObserveRequest(WindowHandle: 42));

        Assert.NotNull(target);
        Assert.Equal(42, target!.WindowHandle);
        Assert.True(target.TargetsWindow);
    }

    [Fact]
    public void FromRequest_TitleAndHandle_KeepsHandle()
    {
        var target = ComputerUseObserveTarget.FromRequest(
            new ComputerUseObserveRequest(
                WindowTitle: "Notepad",
                WindowProcessName: "notepad",
                WindowHandle: 99));

        Assert.NotNull(target);
        Assert.Equal(99, target!.WindowHandle);
        Assert.Equal("Notepad", target.WindowTitle);
        Assert.Equal("notepad", target.WindowProcessName);
    }

    [Fact]
    public void FromRequest_ZeroHandleWithoutTitle_IsUntargeted()
    {
        var target = ComputerUseObserveTarget.FromRequest(
            new ComputerUseObserveRequest(WindowHandle: 0));

        Assert.Null(target);
    }

    [Fact]
    public void FromRequest_MonitorIndexOnly_BuildsMonitorTarget()
    {
        var target = ComputerUseObserveTarget.FromRequest(
            new ComputerUseObserveRequest(MonitorIndex: 1));

        Assert.NotNull(target);
        Assert.Equal(1, target!.MonitorIndex);
        Assert.False(target.TargetsWindow);
    }

    [Fact]
    public void FromRequest_EmptyRequest_IsUntargeted()
    {
        Assert.Null(ComputerUseObserveTarget.FromRequest(new ComputerUseObserveRequest()));
    }
}
