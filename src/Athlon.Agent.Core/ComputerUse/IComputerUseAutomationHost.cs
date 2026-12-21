namespace Athlon.Agent.Core.ComputerUse;

public sealed record ComputerUseObserveRequest(
    bool IncludeUiTree = true,
    int MaxTreeDepth = ComputerUseSettingsDefaults.DefaultMaxTreeDepth,
    int MaxNodes = ComputerUseSettingsDefaults.DefaultMaxNodes,
    int? MonitorIndex = null,
    string? WindowTitle = null,
    string? WindowProcessName = null,
    long? WindowHandle = null);

/// <summary>
/// Optional capture target for <see cref="ComputerUseObserveRequest"/>. Without a target the host
/// captures whichever monitor holds the cursor, which forced the model to move the real pointer and
/// raise the window it wanted before it could see it.
///
/// <para>
/// <see cref="WindowHandle"/> exists because a title is an inference, and an inference that fails
/// silently is worse than no target at all. A caller that already holds the native handle — every
/// <c>listWindows</c> or <c>activate</c> result carries one — names the window exactly, while the
/// title route has to re-find it by substring, and the process route has to re-identify it by name.
/// When neither can be resolved the observation used to fall through to the cursor monitor, so the
/// caller received a correct picture of the wrong window: the agent's own shell, sitting on top.
/// Nothing in that frame says "this is not your target", and the coordinates described a different
/// window. Preferring the handle removes the guess.
/// </para>
/// </summary>
public sealed record ComputerUseObserveTarget(
    int? MonitorIndex = null,
    string? WindowTitle = null,
    string? WindowProcessName = null,
    long? WindowHandle = null)
{
    /// <summary>True when this target names a window by handle, title or process rather than a monitor.</summary>
    public bool TargetsWindow => WindowHandle is > 0
        || !string.IsNullOrWhiteSpace(WindowTitle)
        || !string.IsNullOrWhiteSpace(WindowProcessName);

    /// <summary>
    /// Builds the capture target from an observe request. Handle alone is enough: dropping hwnd when
    /// title/monitor are empty used to fall through to the cursor-monitor BitBlt and show whichever
    /// window sat on top (usually the agent shell) instead of the operated application.
    /// </summary>
    public static ComputerUseObserveTarget? FromRequest(ComputerUseObserveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.WindowHandle is > 0
            || request.MonitorIndex is not null
            || !string.IsNullOrWhiteSpace(request.WindowTitle)
            || !string.IsNullOrWhiteSpace(request.WindowProcessName))
        {
            return new ComputerUseObserveTarget(
                request.MonitorIndex,
                request.WindowTitle,
                request.WindowProcessName,
                request.WindowHandle is > 0 ? request.WindowHandle : null);
        }

        return null;
    }
}

public sealed record ComputerUseObservation(
    string FrameId,
    ImageAttachment? Screenshot,
    int Left,
    int Top,
    int Width,
    int Height,
    double DpiScale,
    int CursorX,
    int CursorY,
    string ForegroundWindowTitle,
    string ForegroundProcessName,
    string UiTreeJson,
    int ImageWidth = 0,
    int ImageHeight = 0,
    string? AppliedAction = null,
    string? UsedElementId = null,
    int? ResolvedX = null,
    int? ResolvedY = null,
    string? ResolvedVia = null,
    string? CoordinateSpace = null,
    string? CaptureVia = null,
    string? UiTreeError = null,
    bool UiTreePartial = false,
    /// <summary>Wire value from <see cref="ComputerUseDisturbancePolicy.ToWireValue"/> when an action ran.</summary>
    string? DisturbanceLevel = null,
    /// <summary>True when the action used posted window messages instead of the system input queue.</summary>
    bool? BackgroundInput = null,
    /// <summary>True when the action's target rectangle changed pixels. Null on a plain observe.</summary>
    bool? ScreenChanged = null,
    /// <summary>
    /// True when this observe repeated the previous frame because the target's pixels matched.
    /// The screenshot is omitted; the previous snapshot's picture still applies.
    /// </summary>
    bool? FrameUnchanged = null,
    /// <summary>One of <see cref="ComputerUseStepStatus"/> when an action just ran.</summary>
    string? StepStatus = null,
    /// <summary>
    /// True when a value write was applied and read back. False when the screen did not move.
    /// Null when this result is not a completion verdict.
    /// </summary>
    bool? StepDone = null);

public sealed record ComputerUseInteractRequest(
    string FrameId,
    string Action,
    string? ElementId = null,
    int? X = null,
    int? Y = null,
    int? EndX = null,
    int? EndY = null,
    string? Text = null,
    string? Key = null,
    int ScrollDelta = 0,
    int? ImageX = null,
    int? ImageY = null,
    int? EndImageX = null,
    int? EndImageY = null,
    /// <summary>
    /// Level 1: skip posted window messages and drive the real system mouse/keyboard queue.
    /// The tool layer must already have allowed this; the host only honours the request.
    /// </summary>
    bool ForceSystemInput = false,
    /// <summary>
    /// The user approved this call after <see cref="ComputerUseErrorCodes.ConfirmationRequired"/>.
    /// An application grant is not this flag: irreversible actions stay gated until it is set.
    /// </summary>
    bool ConfirmRisk = false);

public sealed record ComputerUseWaitRequest(
    string Condition,
    string? ElementId = null,
    string? Name = null,
    string? WindowTitle = null,
    int TimeoutMs = 5000);

public interface IComputerUseAutomationHost
{
    Task<ComputerUseObservation> ObserveAsync(
        ComputerUseObserveRequest request,
        CancellationToken cancellationToken = default);

    Task<ComputerUseObservation> InteractAsync(
        ComputerUseInteractRequest request,
        CancellationToken cancellationToken = default);

    Task<string> WaitAsync(
        ComputerUseWaitRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases every pointer button and key a held-input action left down.
    ///
    /// Held input is stateful, so it needs an explicit escape hatch: a cancelled run, a failed step or
    /// an aborted program must not leave the desktop with a stuck button. Callers invoke this from
    /// their cleanup path, which is why it takes no frame and never validates one.
    /// </summary>
    Task ReleaseInputsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Immediately interrupts any in-flight observe / interact / wait and releases held inputs.
    ///
    /// Used by chat Stop: cooperative cancellation alone is too slow while settle / drag delays /
    /// helper inject are still running. Does not wait on the operation gate.
    /// </summary>
    void Abort();

    /// <summary>
    /// Brings the Athlon shell above apps Computer Use just touched (Edge after launchApp, …).
    /// No-op when <see cref="ComputerUseSettings.KeepAgentInForeground"/> is off.
    /// </summary>
    void KeepAgentInForeground();
}
