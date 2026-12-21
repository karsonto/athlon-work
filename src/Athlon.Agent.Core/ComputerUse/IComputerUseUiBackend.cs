namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// One UI Automation tree capture request. Mirrors the arguments the App layer already computes,
/// but carries only primitives so the work can run in another process.
/// </summary>
public sealed record ComputerUseUiCaptureRequest(
    int MaxDepth,
    int MaxNodes,
    int? MonitorLeft = null,
    int? MonitorTop = null,
    int? MonitorWidth = null,
    int? MonitorHeight = null,
    int? ImageWidth = null,
    int? ImageHeight = null,
    nint RootHandle = default);

/// <summary>
/// Result of one capture. <see cref="Token"/> scopes the element ids: a later action must hand the
/// same token back together with an id from <see cref="ElementIds"/>. Native handles never leave the
/// backend, which is what lets the same contract be fulfilled in-process or by the helper process.
/// </summary>
public sealed record ComputerUseUiCaptureResult(
    string Token,
    string Json,
    IReadOnlyCollection<string> ElementIds,
    string ForegroundWindowTitle,
    string ForegroundProcessName,
    nint ForegroundWindowHandle,
    // True when the walk hit its depth/node budget or a control vanished mid-read. The rows that did
    // come back are valid, but a caller must not conclude "the control is absent" from a partial list.
    bool Partial = false);

/// <summary>Identity of the window that currently owns the foreground.</summary>
public sealed record ComputerUseForegroundWindowInfo(
    nint Handle,
    string Title,
    string ProcessName);

/// <summary>
/// The UI Automation half of Computer Use, behind a handle-free seam.
///
/// The previous shape leaked <c>AutomationElement</c> into the host, which pinned the whole feature
/// to this process: a COM object cannot cross a process boundary, so the helper could never own UI
/// Automation. Everything here is primitives plus a capture <em>token</em>, and element ids are only
/// meaningful together with the token they came from.
/// </summary>
/// <remarks>
/// Implementations may block on cross-process COM, so callers wrap them in the existing bounded
/// runner. Unknown or expired tokens surface as <c>false</c> / <c>Unavailable</c> rather than
/// throwing, matching the old "element disappeared" behaviour.
/// </remarks>
public interface IComputerUseUiBackend
{
    ComputerUseUiCaptureResult Capture(ComputerUseUiCaptureRequest request);

    bool TryGetClickablePoint(string token, string elementId, out int x, out int y);

    ComputerUseElementActionResult TryExecuteElementAction(
        string token,
        string elementId,
        string action,
        string? key,
        int scrollDelta,
        string? text);

    bool IsElementAvailable(string token, string elementId);

    /// <summary>
    /// Physical desktop bounds of one element, used to outline the target before acting on it.
    /// Returns false when the token expired or the element has no usable rectangle.
    /// </summary>
    bool TryGetElementBounds(
        string token,
        string elementId,
        out int x,
        out int y,
        out int width,
        out int height);

    /// <summary>
    /// Live role, accessible name and bounds of one element. The name is not the control's value.
    /// Returns false when the token expired or the element is gone.
    /// </summary>
    bool TryDescribeElement(
        string token,
        string elementId,
        out ComputerUseElementIdentity identity);

    /// <summary>
    /// True when <paramref name="elementId"/> is still on the desktop, or when
    /// <paramref name="name"/> matches some visible control. Used by the wait conditions, which
    /// deliberately work without a live frame.
    /// </summary>
    bool MatchesCurrentDesktop(string? token, string? elementId, string? name);

    ComputerUseForegroundWindowInfo GetForegroundWindowIdentity();
}

/// <summary>
/// The input half of Computer Use. <c>SendInput</c> is per-process only in the sense that it needs a
/// desktop-attached process, so the helper can own it just as well as the UI process.
/// </summary>
public interface IComputerUseInputBackend
{
    Task ExecuteAsync(
        string action,
        int x,
        int y,
        int? endX,
        int? endY,
        string? text,
        string? key,
        int scrollDelta,
        CancellationToken cancellationToken);

    /// <summary>
    /// Posts one action straight into a window's message queue, so the operated application never has
    /// to be the foreground window.
    ///
    /// System input (SendInput) needs the target in front: the first synthetic click activates the
    /// window under the pointer, which is exactly the "the software jumps to the front while the agent
    /// works" behaviour this route removes. Posting leaves z-order and focus untouched, at the price
    /// that some frameworks ignore synthetic messages — hence the false return and the caller's
    /// documented fallback to system input.
    /// </summary>
    /// <returns>True when the action was posted and the target accepted it.</returns>
    Task<bool> TryExecuteBackgroundAsync(
        nint windowHandle,
        string action,
        int screenX,
        int screenY,
        string? text,
        string? key,
        CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>
    /// Whether this backend can post window-directed input without moving the system pointer.
    ///
    /// The in-process input service cannot; only the helper's PostMessage path can. Callers that
    /// prefer background input must refuse coordinate injection when this is false rather than
    /// silently falling through to SendInput and claiming Level 4.
    /// </summary>
    bool SupportsBackgroundInput => false;

    /// <summary>
    /// Best-effort interrupt of in-flight inject / drag delays and release of held buttons/keys.
    /// Must not wait for the caller's operation gate; Stop needs this to return immediately.
    /// </summary>
    void Abort()
    {
    }
}
