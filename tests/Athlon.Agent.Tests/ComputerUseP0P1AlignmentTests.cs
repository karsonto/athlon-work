using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Pins the P0/P1 Computer Use fixes against the dsh alignment plan: target hwnd for background
/// input, ForceSystemInput plumbing, honest capabilities, element action names, and grant recording.
/// </summary>
public sealed class ComputerUseP0P1AlignmentTests
{
    [Fact]
    public void Methods_DoNotAdvertiseUnimplementedApis()
    {
        // launchApp is implemented: exclusive CU mode has no shell tool, and taskbar clicks need
        // system input which is blocked by default — so opening Edge requires Process.Start.
        Assert.Contains("launchApp", CuaTool.Methods);
        Assert.DoesNotContain("mouseMove", CuaTool.Methods);
        Assert.DoesNotContain("toggleMouse", CuaTool.Methods);
        Assert.DoesNotContain("paste", CuaTool.Methods);
        Assert.DoesNotContain("sendKeyEvent", CuaTool.Methods);
        Assert.Contains("show", CuaTool.Methods);
        Assert.Contains("activate", CuaTool.Methods);
        Assert.Contains("selectText", CuaTool.Methods);
    }

    [Fact]
    public void InteractRequest_CarriesForceSystemInput()
    {
        var request = new ComputerUseInteractRequest("frame_1", "click", ForceSystemInput: true);
        Assert.True(request.ForceSystemInput);
        Assert.False(new ComputerUseInteractRequest("frame_1", "click").ForceSystemInput);
    }

    [Fact]
    public void InputBackend_DefaultsToNoBackgroundSupport()
    {
        // The in-process SendInput path must not claim Level-4 background posting.
        IComputerUseInputBackend backend = new NullInputBackend();
        Assert.False(backend.SupportsBackgroundInput);
    }

    [Theory]
    [InlineData("invoke", true)]
    [InlineData("set_value", true)]
    [InlineData("select_text", true)]
    [InlineData("click", true)]
    [InlineData("type_text", true)]
    [InlineData("drag", false)]
    public void ElementNativeForm_IncludesInvokeSetValueSelectText(string action, bool expected) =>
        Assert.Equal(expected, ComputerUseResolveStrategyClassifier.HasElementNativeForm(action));

    [Fact]
    public void HardNativeOnly_CoversSetValueAndSelectText()
    {
        Assert.True(ComputerUseActionKinds.IsHardNativeOnlyAction("set_value"));
        Assert.True(ComputerUseActionKinds.IsHardNativeOnlyAction("select_text"));
        Assert.False(ComputerUseActionKinds.IsHardNativeOnlyAction("invoke"));
        Assert.False(ComputerUseActionKinds.IsHardNativeOnlyAction("type_text"));
    }

    [Fact]
    public void SelectText_PlansTextPatternNotValueTyping()
    {
        var plan = ComputerUseElementActionResolver.Plan("select_text", key: null, scrollDelta: 0, text: "hello");
        Assert.NotNull(plan);
        Assert.Equal(ComputerUseElementPattern.Text, plan!.Pattern);
        Assert.Equal("hello", plan.Value);
    }

    [Fact]
    public void SetValue_PlansValuePattern()
    {
        var plan = ComputerUseElementActionResolver.Plan("set_value", key: null, scrollDelta: 0, text: "hi");
        Assert.NotNull(plan);
        Assert.Equal(ComputerUseElementPattern.Value, plan!.Pattern);
    }

    [Fact]
    public void Invoke_IsPointerActionForCoordinateFallback() =>
        Assert.True(ComputerUseActionKinds.IsPointerAction("invoke"));

    [Fact]
    public void BackgroundInputUnavailable_IsDistinctErrorCode()
    {
        Assert.Equal("cua.background_input_unavailable", ComputerUseErrorCodes.BackgroundInputUnavailable);
        Assert.NotEqual(ComputerUseErrorCodes.SystemInputBlocked, ComputerUseErrorCodes.BackgroundInputUnavailable);
    }

    [Fact]
    public async Task ApprovalGate_RecordsAllowedAndDenied()
    {
        var store = new InMemoryCuaApplicationGrantStore();
        var gate = new CuaApplicationApprovalGate(store);
        var definition = new ToolDefinition(
            "cua",
            "test",
            ToolSchema.Object().Build(),
            RequiresApproval: true);
        Assert.True(ToolCallArguments.TryParse(
            """{"method":"getState","params":{"selector":"Notepad","processName":"notepad","executablePath":"C:\\Windows\\System32\\notepad.exe"}}""",
            out var args,
            out _));

        await gate.OnApprovalDecisionAsync(definition, args!, ToolApprovalDecision.Approved);
        Assert.Equal(CuaGrantDecision.Allowed, await store.DecideAsync(@"C:\Windows\System32\notepad.exe"));

        await gate.OnApprovalDecisionAsync(definition, args!, ToolApprovalDecision.Denied);
        Assert.Equal(CuaGrantDecision.Denied, await store.DecideAsync(@"C:\Windows\System32\notepad.exe"));
    }

    [Fact]
    public async Task ApprovalGate_RiskConfirmationDoesNotChangeTheAppGrant()
    {
        var store = new InMemoryCuaApplicationGrantStore();
        var gate = new CuaApplicationApprovalGate(store);
        var definition = new ToolDefinition(
            "cua",
            "test",
            ToolSchema.Object().Build(),
            RequiresApproval: true);
        Assert.True(ToolCallArguments.TryParse(
            """{"method":"getState","params":{"selector":"Notepad","processName":"notepad","executablePath":"C:\\Windows\\System32\\notepad.exe"}}""",
            out var allowed,
            out _));
        await gate.OnApprovalDecisionAsync(definition, allowed!, ToolApprovalDecision.Approved);

        Assert.True(ToolCallArguments.TryParse(
            """{"method":"click","params":{"selector":"Notepad","confirmRisk":true}}""",
            out var risky,
            out _));

        // A saved allowance must not skip the card for this call.
        Assert.False(await gate.IsPreApprovedAsync(definition, risky!));

        // Denying the irreversible action must not ban Notepad.
        await gate.OnApprovalDecisionAsync(definition, risky!, ToolApprovalDecision.Denied);
        Assert.Equal(CuaGrantDecision.Allowed, await store.DecideAsync(@"C:\Windows\System32\notepad.exe"));
    }

    [Fact]
    public void AppHandle_StoresExecutablePath()
    {
        var session = new CuaSessionHandles();
        var app = session.GetOrAddApp("Title", "proc", null, @"C:\Apps\foo.exe");
        Assert.Equal(@"C:\Apps\foo.exe", app.ExecutablePath);
        Assert.Same(app, session.GetOrAddApp("Other", "proc", null, @"C:\Apps\foo.exe"));
    }

    private sealed class NullInputBackend : IComputerUseInputBackend
    {
        public Task ExecuteAsync(
            string action,
            int x,
            int y,
            int? endX,
            int? endY,
            string? text,
            string? key,
            int scrollDelta,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
