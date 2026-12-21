namespace Athlon.Agent.Core.ComputerUse;

/// <summary>Version of the persisted Computer Use performance profile, bumped when defaults change.</summary>
public static class ComputerUsePerformanceProfile
{
    /// <summary>
    /// 1 — faster capture profile: 1024px/quality-70 screenshots, 50ms settle sampling with two
    /// minimum samples, and a 250-node observation cap.
    /// </summary>
    public const int CurrentVersion = 1;
}

/// <summary>
/// Tunables for the Computer Use runtime. Every value here replaces a previously
/// hardcoded constant, so all defaults preserve the pre-optimization behavior.
/// </summary>
public sealed class ComputerUseSettings
{
    // ---- Observation shape (token + UIA traversal cost) --------------------

    /// <summary>Default for <c>computer_observe.max_tree_depth</c> when the model omits it.</summary>
    public int DefaultMaxTreeDepth { get; set; } = ComputerUseSettingsDefaults.DefaultMaxTreeDepth;

    /// <summary>Default for <c>computer_observe.max_nodes</c> when the model omits it.</summary>
    public int DefaultMaxNodes { get; set; } = ComputerUseSettingsDefaults.DefaultMaxNodes;

    // ---- Screenshot encoding (token + bandwidth) --------------------------

    /// <summary>Longest edge of the encoded screenshot in pixels; larger frames are downscaled.</summary>
    public int ScreenshotMaxLongestEdge { get; set; } = 1024;

    /// <summary>JPEG quality level (1-100) for encoded screenshots.</summary>
    public int ScreenshotJpegQuality { get; set; } = 70;

    /// <summary>
    /// Upper bound on UI tree nodes for one observation, whatever <c>maxElements</c> the model asks
    /// for. A walk of 400+ nodes costs a full accessibility pass plus the tokens to read it, and the
    /// extra nodes are mostly chrome the model does not act on. Raise it for a genuinely deep app.
    /// </summary>
    public int ObserveNodeCap { get; set; } = 250;

    /// <summary>
    /// When true, keyboard-only actions (type_text / key / hotkey) skip the post-action
    /// screenshot and let the model call computer_observe when it needs to verify.
    ///
    /// Default off: skipping the screenshot both saves tokens and hides silent failures — a typed
    /// message that never reached the control still reported success, and the run continued on an
    /// image the action had already invalidated. Opt in only when the token cost is measured.
    /// </summary>
    public bool SkipScreenshotForKeyboardActions { get; set; }

    // ---- Post-action settling (latency) -----------------------------------

    /// <summary>Delay between desktop stability samples.</summary>
    public int SettleSampleIntervalMs { get; set; } = 50;

    /// <summary>Upper bound on stability samples before giving up.</summary>
    public int SettleMaxSamples { get; set; } = 8;

    /// <summary>Minimum samples before a stable verdict may be returned.</summary>
    public int SettleMinimumSamples { get; set; } = 2;

    /// <summary>
    /// Which performance profile the persisted values belong to. Settings written before the
    /// 2026-12 speed pass carry 0 and are migrated once to the faster defaults; anything the user
    /// changed away from the old defaults is left alone and only stamped.
    /// </summary>
    public int PerformanceProfileVersion { get; set; }

    /// <summary>Minimum samples for layout-neutral actions (type_text / key / scroll).</summary>
    public int SettleKeyboardMinimumSamples { get; set; } = 2;

    /// <summary>Consecutive identical signatures required to call the desktop stable.</summary>
    public int SettleRequiredConsecutiveMatches { get; set; } = 2;

    /// <summary>Fallback delay when the display driver cannot provide sampled pixels.</summary>
    public int SettleFallbackDelayMs { get; set; } = 250;

    // ---- Overlay handling (latency) ---------------------------------------

    /// <summary>
    /// When true, hide the floating Computer Use monitor around capture and input. Default
    /// <c>false</c>: window-targeted Graphics Capture never includes that preview, and Hide/Show
    /// looked like the monitor was closing. Turn on only when using cursor-monitor BitBlt and the
    /// preview contaminates the frame the model reasons from.
    /// </summary>
    public bool HideMonitorDuringCapture { get; set; }

    /// <summary>Wait after hiding the Computer Use overlay before capturing or acting.</summary>
    public int OverlayHideDelayMs { get; set; } = 80;

    // ---- Activity indicator (user awareness) -------------------------------

    /// <summary>
    /// Draw a short pulse/outline where Computer Use is about to act. On by default: an agent moving
    /// the real pointer is hard to follow otherwise, and the indicator is what makes an unwanted
    /// action visible before it lands.
    /// </summary>
    public bool ShowActivityIndicator { get; set; } = true;

    /// <summary>
    /// How long to hold before injecting pointer input so the indicator is visible first. Kept small
    /// because it adds to every action's latency.
    /// </summary>
    public int ActivityIndicatorLeadMs { get; set; } = 160;

    // ---- UI Automation bounds (latency) -----------------------------------

    /// <summary>
    /// When true (default), UI Automation and input injection run in the out-of-process helper, so a
    /// hung target application cannot block the host UI thread. The host falls back to its in-process
    /// implementation automatically when the helper executable is not deployed.
    /// </summary>
    public bool UseHelperBackend { get; set; } = true;

    /// <summary>
    /// Timeout for a single bounded UI Automation call. 0 or less uses the default.
    ///
    /// 5 seconds was tuned for native windows. WebView2-hosted shells (the OA client among them)
    /// walk a provider per DOM node, so a 400-node read overran the budget and the whole observation
    /// failed with <c>uia_timeout</c> — the model then had no tree at all and retried blindly.
    /// </summary>
    public int UiaCallTimeoutMs { get; set; } = 15000;

    /// <summary>Maximum concurrent in-flight UI Automation calls.</summary>
    public int UiaMaxConcurrentCalls { get; set; } = 4;

    /// <summary>
    /// Whether a window-targeted observation may fall back to a desktop capture when the window
    /// cannot be rendered. Default <c>false</c>.
    ///
    /// The fallback is what made Computer Use report the agent's own window as the app it was
    /// operating: a desktop rectangle shows whichever window is on top, so a covered target silently
    /// produced a wrong picture with no error at all. Failing loudly is better than a plausible lie —
    /// turn this on only when a window genuinely refuses every capture route and a coarse view still
    /// helps, and expect the coordinates to describe the desktop rather than the window.
    /// </summary>
    public bool AllowDesktopFallbackForWindowTargets { get; set; }

    /// <summary>
    /// Whether pointer and keyboard actions prefer posted window messages over the system input
    /// queue. Default <c>true</c>.
    ///
    /// System input activates the window under the pointer as a side effect, so a run kept stealing
    /// the user's focus mid-task. Posting leaves z-order and focus alone; when the target ignores
    /// synthetic messages the action falls through to system input, which the audit log records as
    /// <c>background_input = false</c>.
    /// </summary>
    public bool PreferBackgroundInput { get; set; } = true;

    /// <summary>
    /// After Computer Use observes or acts on another app (Edge, …), force the Athlon main window
    /// back to the foreground. Default <c>true</c>: ShellExecute / first paint otherwise leaves the
    /// target covering 灵枢 even though window-targeted capture does not need it in front.
    /// </summary>
    public bool KeepAgentInForeground { get; set; } = true;

    /// <summary>
    /// Whether the system mouse and keyboard queue is off limits. Default <c>false</c> so Computer
    /// Use can drive the whole desktop (games, CEF shells, apps that ignore PostMessage).
    ///
    /// <para>
    /// This is Level 1 in <see cref="ComputerUseDisturbanceLevel"/>: it moves the real pointer and
    /// takes input away from whoever is typing. While it is set, the <c>useSystemInput</c> parameter
    /// is removed from the tool schema entirely rather than rejected at call time — a parameter the
    /// model can see is one it will eventually try, and each refusal costs a round trip plus a
    /// confused retry.
    /// </para>
    /// <para>
    /// Turning the block off does not force system input on every call: actions still start
    /// window-targeted / background, and escalate (see <see cref="AutoEscalateUnchangedBackground"/>)
    /// only when the soft channel fails or leaves the frame unchanged.
    /// </para>
    /// </summary>
    public bool BlockSystemInput { get; set; }

    /// <summary>
    /// When a posted background action claims success but the target pixels did not move (CEF,
    /// Steam, many games), automatically retry once with real system input after activating the
    /// target window. Default <c>true</c>. Has no effect while <see cref="BlockSystemInput"/> is on.
    /// </summary>
    public bool AutoEscalateUnchangedBackground { get; set; } = true;

    // ---- Pointer input (latency) ------------------------------------------

    /// <summary>Delay between the two clicks of a double_click.</summary>
    public int DoubleClickIntervalMs { get; set; } = 80;

    /// <summary>Delay after mouse-down before drag movement starts, so the target can arm.</summary>
    public int DragArmDelayMs { get; set; } = 120;

    /// <summary>Interpolated movement steps for a drag.</summary>
    public int DragSteps { get; set; } = 16;

    /// <summary>Delay between drag movement steps.</summary>
    public int DragStepDelayMs { get; set; } = 16;

    /// <summary>Delay with the button held before releasing at the drag destination.</summary>
    public int DragHoldDelayMs { get; set; } = 80;

    // ---- Desktop capture session (scheduled runs) -------------------------

    /// <summary>Wait after minimizing the shell before BitBlt in unattended (scheduled) runs.</summary>
    public int DesktopCaptureSettleDelayMs { get; set; } = 150;

    // ---- Attachment lifecycle (disk) --------------------------------------

    /// <summary>
    /// Maximum number of Computer Use frame screenshots kept per session on disk.
    /// Zero or less disables pruning.
    /// </summary>
    public int MaxScreenshotsPerSession { get; set; } = 200;

    /// <summary>Age in minutes after which Computer Use frame screenshots are deleted. Zero disables.</summary>
    public int ScreenshotRetentionMinutes { get; set; } = 1440;
}
