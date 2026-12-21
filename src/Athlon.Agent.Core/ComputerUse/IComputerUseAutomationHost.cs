namespace Athlon.Agent.Core.ComputerUse;

public sealed record ComputerUseObserveRequest(
    bool IncludeUiTree = true,
    int MaxTreeDepth = ComputerUseSettingsDefaults.DefaultMaxTreeDepth,
    int MaxNodes = ComputerUseSettingsDefaults.DefaultMaxNodes,
    int? MonitorIndex = null,
    string? WindowTitle = null,
    string? WindowProcessName = null);

/// <summary>
/// Optional capture target for <see cref="ComputerUseObserveRequest"/>. Without a target the host
/// captures whichever monitor holds the cursor, which forced the model to move the real pointer and
/// raise the window it wanted before it could see it.
/// </summary>
public sealed record ComputerUseObserveTarget(
    int? MonitorIndex = null,
    string? WindowTitle = null,
    string? WindowProcessName = null);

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
    bool UiTreePartial = false);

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
    int? EndImageY = null);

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
}
