namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Stable error codes reported by Computer Use.
///
/// The codes are a contract with the model: retry logic, downgrade decisions and the hints attached
/// to a failure all key off them, and the tool layer matches codes rather than message prose. They
/// used to be string literals at each throw site, which meant a caller could only distinguish "the
/// window could not be rendered" from nothing at all — and the session logs show a run that kept
/// retrying the same target because a version mismatch and a mid-restore window read identically.
/// </summary>
public static class ComputerUseErrorCodes
{
    // ---- target resolution -------------------------------------------------

    /// <summary>No visible window matches the requested title/process.</summary>
    public const string WindowNotFound = "window_not_found";

    /// <summary>
    /// The request named Athlon's own Computer Use floating monitor/overlay — distinct from
    /// <see cref="WindowNotFound"/> so the model stops retrying title variants of the mode name.
    /// </summary>
    public const string SelfChromeTargeted = "self_chrome_targeted";

    /// <summary>
    /// The window exists but has no composited frames because it is minimized. Distinct from
    /// <see cref="WindowCaptureUnavailable"/> so the caller can escalate to Level 3 <c>show</c>
    /// instead of retrying a capture that cannot succeed by construction.
    /// </summary>
    public const string WindowMinimized = "window_minimized";

    /// <summary>No capture route works on this machine for this window.</summary>
    public const string WindowCaptureUnavailable = "window_capture_unavailable";

    // ---- frame validity ----------------------------------------------------

    /// <summary>The supplied frame is no longer the current observation.</summary>
    public const string StaleFrame = "stale_frame";

    /// <summary>
    /// The desktop changed in a way that invalidates pixel coordinates: the region moved or was
    /// rescaled between observation and action, so the same numbers now name a different place.
    /// </summary>
    public const string WindowChanged = "window_changed";

    /// <summary>
    /// The action needs pixel coordinates but no successful screenshot exists for the target, or the
    /// last one aged out. Coordinates are only meaningful relative to a picture.
    /// </summary>
    public const string ScreenshotRequired = "screenshot_required";

    /// <summary>The frame's coordinate space does not match the units the request assumed.</summary>
    public const string CoordinateSpaceChanged = "coordinate_space_changed";

    /// <summary>The element id does not belong to the frame the request named.</summary>
    public const string UnknownElement = "unknown_element";

    /// <summary>
    /// The live control no longer matches the snapshot: its role, label or bounds moved. The id must
    /// not be acted on. A fresh getState assigns new ids.
    /// </summary>
    public const string StaleTarget = "stale_target";

    /// <summary>
    /// The action looks like a send, delete, purchase or password entry. It did not run. The same
    /// call with <c>confirmRisk:true</c> asks the user; an app grant does not cover it.
    /// </summary>
    public const string ConfirmationRequired = "confirmation_required";

    // ---- permissions and gating -------------------------------------------

    /// <summary>The system mouse/keyboard queue is disabled by settings.</summary>
    public const string SystemInputBlocked = "cua.system_input_blocked";

    /// <summary>
    /// Window-directed posted input is required but the backend cannot deliver it (no helper).
    /// Distinct from <see cref="SystemInputBlocked"/> so the caller can deploy the helper rather
    /// than asking to take over the real pointer.
    /// </summary>
    public const string BackgroundInputUnavailable = "cua.background_input_unavailable";

    /// <summary>The named application has not been approved for this session.</summary>
    public const string AppAccessDenied = "app_access_denied";

    /// <summary>The request is missing a required parameter or names an unknown method.</summary>
    public const string InvalidArgs = "invalid_args";

    // ---- host health -------------------------------------------------------

    /// <summary>A bounded UI Automation read exceeded its budget.</summary>
    public const string UiaTimeout = "uia_timeout";

    /// <summary>The targeted element disappeared mid-operation.</summary>
    public const string ElementGone = "element_gone";

    /// <summary>
    /// Whether <paramref name="code"/> describes a condition the caller can fix by observing again
    /// and retrying, as opposed to a configuration or permission fault that retrying cannot change.
    ///
    /// This is what keeps a run from looping: a <see cref="WindowMinimized"/> or
    /// <see cref="SystemInputBlocked"/> result needs a different action, while
    /// <see cref="StaleFrame"/> just needs a fresh frame.
    /// </summary>
    public static bool IsRetryable(string? code) => code is
        StaleFrame or StaleTarget or WindowChanged or ScreenshotRequired or UiaTimeout or ElementGone;
}
