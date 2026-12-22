using System.Security.Cryptography;
using System.Windows.Automation;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>Desktop capture and observation assembly.</summary>
public sealed partial class ComputerUseAutomationHost
{
    private async Task<ComputerUseObservation> ObserveCoreAsync(
        ComputerUseObserveRequest request,
        ComputerUsePhaseTimings phaseTimings,
        CancellationToken cancellationToken)
    {
        var maxDepth = Math.Clamp(
            request.MaxTreeDepth,
            ComputerUseObservationLimits.MinTreeDepth,
            ComputerUseObservationLimits.MaxTreeDepth);
        var maxNodes = Math.Clamp(
            request.MaxNodes,
            ComputerUseObservationLimits.MinNodes,
            ComputerUseObservationLimits.MaxNodes);
        phaseTimings.MaxTreeDepth = maxDepth;
        phaseTimings.MaxNodes = maxNodes;

        // Prefer hwnd when the tool named one; title/process alone still work. Never drop a handle
        // just because title was empty — that path used to BitBlt the cursor monitor and feed the
        // floating preview the topmost surface instead of the background target window.
        var target = ComputerUseObserveTarget.FromRequest(request);
        var reused = TryReuseUnchanged(target);
        if (reused is not null)
        {
            phaseTimings.UiTreeChars = reused.UiTreeJson.Length;
            phaseTimings.UiTreeNodes = ComputerUseUiTreeMetrics.CountNodes(reused.UiTreeJson);
            return reused;
        }

        var captureStarted = ComputerUseTiming.Stamp();
        var result = await captureGate.RunHiddenFromCaptureAsync(
            ct => CaptureStateAsync(
                request.IncludeUiTree,
                maxDepth,
                maxNodes,
                ct,
                target: target),
            cancellationToken).ConfigureAwait(false);
        phaseTimings.OverlayHideMs = ComputerUseTiming.ElapsedMs(captureStarted);
        phaseTimings.CaptureMs = phaseTimings.OverlayHideMs;
        phaseTimings.UiTreeChars = result.Ui.Json.Length;
        phaseTimings.UiTreeNodes = ComputerUseUiTreeMetrics.CountNodes(result.Ui.Json);

        // A window- or monitor-targeted observation outlines the captured region, so the user can see
        // which window the agent is looking at. A cursor-monitor capture needs no hint: the pointer
        // already says where it is.
        if (activityHighlighter is { IsEnabled: true } && target is not null)
        {
            activityHighlighter.HighlightRect(
                result.Desktop.Left,
                result.Desktop.Top,
                result.Desktop.Width,
                result.Desktop.Height);
        }

        return await BuildObservationAsync(result, cancellationToken).ConfigureAwait(false);
    }

    private CapturedState CaptureState(
        bool includeUiTree,
        int maxDepth,
        int maxNodes,
        int? monitorX = null,
        int? monitorY = null,
        ComputerUseObserveTarget? target = null)
    {
        var (desktop, rootHandle) = ResolveDesktopCapture(monitorX, monitorY, target);

        // Tell the floating monitor what the agent is looking at, so it can keep a live mirror of
        // that window instead of repainting once per observe. Published here rather than in the tool
        // handler: this is the one place that knows which window or rectangle the capture resolved
        // to, and it runs for every observe, including the ones the model never sees a picture from.
        PublishMirrorTarget(target, desktop, rootHandle);

        if (!includeUiTree)
        {
            return new CapturedState(desktop, EmptyUi(desktop), target, TargetWindowHandle: rootHandle);
        }

        // The picture is already in hand; a failing accessibility read must not take it away. The
        // model can still act on pixels, and a tree-shaped hole is something it can see and retry,
        // whereas a thrown uia_timeout erased the screenshot too and left it with nothing at all.
        try
        {
            var foreground = uiBackend.Capture(new ComputerUseUiCaptureRequest(
                maxDepth,
                maxNodes,
                desktop.Left,
                desktop.Top,
                desktop.Width,
                desktop.Height,
                desktop.ImageWidth,
                desktop.ImageHeight,
                rootHandle));
            return new CapturedState(
                desktop,
                foreground,
                target,
                UiTreePartial: foreground.Partial,
                TargetWindowHandle: rootHandle);
        }
        catch (ComputerUseException ex) when (ex.Code is ComputerUseErrorCodes.UiaTimeout or ComputerUseErrorCodes.ElementGone)
        {
            return new CapturedState(desktop, EmptyUi(desktop), target, ex.Code, TargetWindowHandle: rootHandle);
        }
    }

    private static ComputerUseUiCaptureResult EmptyUi(ComputerUseCapturedDesktop desktop) =>
        new(
            string.Empty,
            "[]",
            Array.Empty<string>(),
            string.Empty,
            string.Empty,
            0);

    /// <summary>
    /// Picks the desktop region to capture. A window target wins over a monitor index, and both win
    /// over the cursor-monitor default, so the model can aim Computer Use at a specific app or
    /// display without the user first moving the pointer or raising the window. The returned handle
    /// is the window whose UI tree should be walked (default when the cursor monitor is used).
    /// </summary>
    private (ComputerUseCapturedDesktop Desktop, nint RootHandle) ResolveDesktopCapture(
        int? monitorX,
        int? monitorY,
        ComputerUseObserveTarget? target)
    {
        if (target is not null)
        {
            // The handle wins over the title. A caller that passed an hwnd names the window exactly,
            // while the title route has to re-find it by substring and can match a different window
            // of the same app — or none, which used to fall through to the cursor monitor and hand
            // back a picture of the agent's own shell.
            if (target.WindowHandle is { } targetHandle && targetHandle != 0)
            {
                if (ComputerUseCaptureService.TryGetWindowBoundsByHandle(
                        targetHandle,
                        out var handleBounds,
                        out var handleWindow))
                {
                    // listWindows can still hand back the floating monitor's hwnd; refuse it by
                    // identity before rendering so the model does not operate Athlon's own chrome.
                    if (ComputerUseCaptureService.TryGetWindowTitle(handleWindow, out var handleTitle)
                        && ComputerUseSelfChrome.IsTarget(
                            handleTitle,
                            ComputerUseCaptureService.TryGetProcessName(handleWindow, out var handleProcess)
                                ? handleProcess
                                : target.WindowProcessName))
                    {
                        throw new ComputerUseException(
                            ComputerUseErrorCodes.SelfChromeTargeted,
                            ComputerUseSelfChrome.RejectionMessage,
                            ComputerUseSelfChrome.RejectionHint);
                    }

                    // Tip/IME hosts under msedge sometimes still carry a live hwnd with empty
                    // client area after first-run; prefer a real frame of the same process.
                    if (ComputerUseCaptureService.TryGetWindowTitle(handleWindow, out var noiseTitle)
                        && ComputerUseWindowNoise.IsNoiseTitle(noiseTitle)
                        && !string.IsNullOrWhiteSpace(target.WindowProcessName)
                        && ComputerUseCaptureService.TryFindLargestWindowByProcess(
                            target.WindowProcessName!,
                            out var noiseBounds,
                            out var noiseHandle))
                    {
                        return RenderTargetWindow(
                            target,
                            noiseBounds,
                            noiseHandle,
                            $"{target.WindowProcessName} (replaced noise hwnd {targetHandle})");
                    }

                    return RenderTargetWindow(
                        target,
                        handleBounds,
                        handleWindow,
                        $"{target.WindowTitle ?? "window"} (hwnd {targetHandle})");
                }

                // Mid-create / destroyed splash hwnd (common right after launchApp): fall back to
                // process or title before throwing — "Window N has no usable bounds" stranded Edge
                // runs that already had a real browser frame under a new hwnd.
                if (!string.IsNullOrWhiteSpace(target.WindowProcessName)
                    && ComputerUseCaptureService.TryFindLargestWindowByProcess(
                        target.WindowProcessName!,
                        out var processFallbackBounds,
                        out var processFallbackHandle))
                {
                    return RenderTargetWindow(
                        target,
                        processFallbackBounds,
                        processFallbackHandle,
                        $"{target.WindowProcessName} (hwnd {targetHandle} had no bounds)");
                }

                if (!string.IsNullOrWhiteSpace(target.WindowTitle)
                    && !ComputerUseWindowNoise.IsNoiseTitle(target.WindowTitle)
                    && ComputerUseCaptureService.TryFindWindowBounds(
                        target.WindowTitle!,
                        target.WindowProcessName,
                        out var titleFallbackBounds,
                        out var titleFallbackHandle))
                {
                    return RenderTargetWindow(
                        target,
                        titleFallbackBounds,
                        titleFallbackHandle,
                        $"{target.WindowTitle} (hwnd {targetHandle} had no bounds)");
                }

                // Named hwnd is minimized: restore once before giving up — observe already targeted it.
                if (ComputerUseCaptureService.IsWindowMinimized(targetHandle)
                    && ComputerUseCaptureService.TryRestoreWindowHandle(targetHandle)
                    && ComputerUseCaptureService.TryGetWindowBoundsByHandle(
                        targetHandle,
                        out var restoredBounds,
                        out var restoredWindow))
                {
                    return RenderTargetWindow(
                        target,
                        restoredBounds,
                        restoredWindow,
                        $"{target.WindowTitle ?? "window"} (restored hwnd {targetHandle})");
                }

                throw new ComputerUseException(
                    ComputerUseCaptureService.IsWindowMinimized(targetHandle)
                        ? ComputerUseErrorCodes.WindowMinimized
                        : ComputerUseErrorCodes.WindowNotFound,
                    ComputerUseCaptureService.IsWindowMinimized(targetHandle)
                        ? $"Window {targetHandle} is minimized, so it has no frame to capture."
                        : $"Window {targetHandle} has no usable bounds.",
                    string.IsNullOrWhiteSpace(target.WindowProcessName)
                        ? "Call cua with method=show (or activate) on that window, then observe again."
                        : "Call cua with method=launchApp or listWindows to refresh the hwnd, then getState again.");
            }

            if (!string.IsNullOrWhiteSpace(target.WindowTitle))
            {
                // Athlon's floating monitor shares this title. Reject it by name before EnumWindows
                // so the model gets a corrective next step instead of a typo-hunt miss list.
                if (ComputerUseSelfChrome.IsTarget(target.WindowTitle, target.WindowProcessName))
                {
                    throw new ComputerUseException(
                        ComputerUseErrorCodes.SelfChromeTargeted,
                        ComputerUseSelfChrome.RejectionMessage,
                        ComputerUseSelfChrome.RejectionHint);
                }

                // Edge tip windows (HintWnd) and similar noise: try the largest real frame of that
                // process before failing — the model often latches onto the tip title from listWindows.
                if (ComputerUseWindowNoise.IsNoiseTitle(target.WindowTitle)
                    && !string.IsNullOrWhiteSpace(target.WindowProcessName)
                    && ComputerUseCaptureService.TryFindLargestWindowByProcess(
                        target.WindowProcessName!,
                        out var noiseFallbackBounds,
                        out var noiseFallbackHandle))
                {
                    return RenderTargetWindow(
                        target,
                        noiseFallbackBounds,
                        noiseFallbackHandle,
                        $"{target.WindowProcessName} (replaced noise title '{target.WindowTitle}')");
                }

                if (!ComputerUseCaptureService.TryFindWindowBounds(
                        target.WindowTitle!,
                        target.WindowProcessName,
                        out var windowBounds,
                        out var windowHandle))
                {
                    // Title miss with a process name: last chance — largest useful window of that process
                    // (and related helpers: steam ↔ steamwebhelper).
                    if (!string.IsNullOrWhiteSpace(target.WindowProcessName)
                        && ComputerUseCaptureService.TryFindLargestWindowByProcess(
                            target.WindowProcessName!,
                            out windowBounds,
                            out windowHandle))
                    {
                        return RenderTargetWindow(
                            target,
                            windowBounds,
                            windowHandle,
                            $"{target.WindowProcessName} (title '{target.WindowTitle}' not found)");
                    }

                    if (TryRestoreThenFind(
                            target.WindowTitle,
                            target.WindowProcessName,
                            out windowBounds,
                            out windowHandle,
                            out var restoredAs))
                    {
                        return RenderTargetWindow(target, windowBounds, windowHandle, restoredAs);
                    }

                    throw new ComputerUseException(
                        ComputerUseErrorCodes.WindowNotFound,
                        DescribeWindowMiss(target.WindowTitle!, target.WindowProcessName));
                }

                return RenderTargetWindow(target, windowBounds, windowHandle, target.WindowTitle!);
            }

            // Title omitted but process named: capture the largest useful window of that process.
            if (!string.IsNullOrWhiteSpace(target.WindowProcessName)
                && ComputerUseCaptureService.TryFindLargestWindowByProcess(
                    target.WindowProcessName!,
                    out var processBounds,
                    out var processHandle))
            {
                return RenderTargetWindow(
                    target,
                    processBounds,
                    processHandle,
                    target.WindowProcessName!);
            }

            if (!string.IsNullOrWhiteSpace(target.WindowProcessName)
                && TryRestoreThenFind(
                    null,
                    target.WindowProcessName,
                    out processBounds,
                    out processHandle,
                    out var processRestoredAs))
            {
                return RenderTargetWindow(target, processBounds, processHandle, processRestoredAs);
            }

            if (target.MonitorIndex is int index)
            {
                return (captureService.CaptureMonitorIndex(index), IntPtr.Zero);
            }
        }

        return (
            monitorX is int x && monitorY is int y
                ? captureService.CaptureAt(x, y)
                : captureService.CaptureCursorMonitor(),
            IntPtr.Zero);

        // Render the window itself rather than a desktop rectangle: a rectangle shows whichever
        // window is on top — usually the agent shell — and raising the target to fix the picture
        // takes the user's focus. Shared by the handle and title routes so a capture failure is
        // reported the same way whichever one named the window.
        (ComputerUseCapturedDesktop Desktop, nint RootHandle) RenderTargetWindow(
            ComputerUseObserveTarget resolvedTarget,
            ComputerUseMonitorBounds windowBounds,
            IntPtr windowHandle,
            string describeAs)
        {
            string? captureFailure = null;
            if (windowCapture is not { IsAvailable: true })
            {
                captureFailure = "no window-capture implementation is available";
            }
            else
            {
                ComputerUseWindowCaptureResult? frame = null;
                try
                {
                    frame = windowCapture
                        .CaptureAsync(windowHandle, cancellationToken: CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    captureFailure = ex.Message;
                }

                if (frame is { Width: > 0, Height: > 0 })
                {
                    return (
                        captureService.CaptureWindowFrame(
                            frame.ImageBytes,
                            frame.Left,
                            frame.Top,
                            frame.Width,
                            frame.Height,
                            ResolveMonitorDpiScale(new ComputerUseMonitorBounds(
                                frame.Left,
                                frame.Top,
                                frame.Left + frame.Width,
                                frame.Top + frame.Height)),
                            null,
                            null),
                        windowHandle);
                }

                captureFailure ??= "the window returned no pixels";
            }

            // The backend knows exactly why it produced nothing — minimized, no usable size, no
            // composited frame, PrintWindow refused. Fold that into the reason so the model gets
            // a distinct situation per cause instead of one sentence that reads the same every
            // time and invites the same retry.
            if (windowCapture?.LastFailureReason is { Length: > 0 } backendReason)
            {
                captureFailure = $"{captureFailure}; {backendReason}";
            }

            // No silent desktop fallback: a desktop rectangle shows whichever window is on top, so
            // the model used to receive a perfectly plausible picture of the *agent* while
            // believing it was looking at the target. A wrong frame is worse than an error — the
            // caller then acts on coordinates that describe a different window.
            if (!_settings.AllowDesktopFallbackForWindowTargets)
            {
                // Report the cause as a distinct code, not one bucket. A minimized window needs
                // Level 3 `show`; a version mismatch needs a rebuild; only a genuine "no frame
                // arrived" is worth observing again. Collapsing them into one code is what made
                // the model retry a dead end until the run ended.
                var cause = ComputerUseWindowCaptureFailure.Classify(captureFailure);
                throw new ComputerUseException(
                    cause == ComputerUseWindowCaptureCause.Minimized
                        ? ComputerUseErrorCodes.WindowMinimized
                        : ComputerUseErrorCodes.WindowCaptureUnavailable,
                    $"Could not render window '{describeAs}' ({captureFailure}).",
                    DescribeCaptureRemedy(resolvedTarget.WindowTitle ?? describeAs, captureFailure));
            }

            // DPI is only used for reporting; a window rect is already in physical pixels.
            return (
                captureService.CaptureRect(
                    windowBounds.Left,
                    windowBounds.Top,
                    windowBounds.Width,
                    windowBounds.Height,
                    ResolveMonitorDpiScale(windowBounds),
                    null,
                    null),
                windowHandle);
        }
    }

    private static double ResolveMonitorDpiScale(ComputerUseMonitorBounds bounds)
    {
        try
        {
            return ComputerUseCaptureService.ProbeDpiScaleAt(
                bounds.Left + (bounds.Width / 2),
                bounds.Top + (bounds.Height / 2));
        }
        catch
        {
            return 1;
        }
    }

    /// <summary>
    /// Decides what the floating monitor may mirror for this capture.
    ///
    /// The rule that matters: a window was requested but the result carries no window handle, so the
    /// pixels in hand describe a desktop rectangle rather than the target. Publishing that as a
    /// display target is what made the monitor show Athlon's own shell — the cursor happened to be
    /// over the agent window, and a desktop capture returns whatever is on top. A live mirror of the
    /// wrong window is worse than a frozen picture of the right one, so this publishes "nothing" with
    /// a reason instead.
    ///
    /// <para>
    /// A cursor-monitor capture with no target at all is different: the model asked for "whatever the
    /// pointer is on", so that rectangle genuinely is what it meant to look at.
    /// </para>
    /// </summary>
    private void PublishMirrorTarget(
        ComputerUseObserveTarget? target,
        ComputerUseCapturedDesktop desktop,
        nint rootHandle)
    {
        if (mirrorTargets is null)
        {
            return;
        }

        if (rootHandle != 0)
        {
            mirrorTargets.Publish(
                (long)rootHandle,
                desktop.Left,
                desktop.Top,
                desktop.Width,
                desktop.Height,
                ComputerUseMirrorTargetKind.Window);
            return;
        }

        // A window was named but nothing window-shaped came back: a desktop rectangle or a monitor
        // capture that cannot stand in for it.
        if (target?.TargetsWindow == true)
        {
            mirrorTargets.Clear(DescribeMirrorUnavailable(target));
            return;
        }

        mirrorTargets.Publish(
            0,
            desktop.Left,
            desktop.Top,
            desktop.Width,
            desktop.Height,
            ComputerUseMirrorTargetKind.Monitor);
    }

    /// <summary>
    /// One-line explanation for the monitor when the requested window cannot be mirrored: the
    /// backend's own words when it has them, otherwise the title that could not be resolved.
    /// </summary>
    private string DescribeMirrorUnavailable(ComputerUseObserveTarget target)
    {
        if (windowCapture?.LastFailureReason is { Length: > 0 } backendReason)
        {
            return backendReason;
        }

        var name = target.WindowTitle
            ?? target.WindowProcessName
            ?? (target.WindowHandle is { } hwnd ? $"hwnd {hwnd}" : "the target window");
        return $"{name} returned no window pixels; the capture fell back to a desktop rectangle.";
    }

    /// <summary>
    /// Restores a minimized / tray match once, then re-runs the visible search. If restore cannot
    /// produce a capturable frame, emit <c>window_minimized</c> with a show/launch hint instead of
    /// an unrelated visible-window miss list.
    /// </summary>
    private static bool TryRestoreThenFind(
        string? title,
        string? processName,
        out ComputerUseMonitorBounds bounds,
        out IntPtr handle,
        out string describeAs)
    {
        bounds = default;
        handle = IntPtr.Zero;
        describeAs = string.Empty;

        if (!ComputerUseCaptureService.TryRestoreMatchingWindow(title, processName, out var hwnd))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(title)
            && ComputerUseCaptureService.TryFindWindowBounds(title!, processName, out bounds, out handle))
        {
            describeAs = $"{title} (restored hwnd {hwnd})";
            return true;
        }

        if (!string.IsNullOrWhiteSpace(processName)
            && ComputerUseCaptureService.TryFindLargestWindowByProcess(processName!, out bounds, out handle))
        {
            describeAs = $"{processName} (restored hwnd {hwnd})";
            return true;
        }

        // Restore did not yield a visible frame (true tray-only / cloaked). Steer to show/launchApp.
        ComputerUseCaptureService.TryFindNonCapturableMatchingWindow(
            title,
            processName,
            out var stillHwnd,
            out var matchedTitle,
            out var matchedProcess,
            out var isMinimized);
        var label = !string.IsNullOrWhiteSpace(matchedTitle)
            ? $"'{matchedTitle}'"
            : !string.IsNullOrWhiteSpace(title)
                ? $"'{title}'"
                : $"process '{matchedProcess}'";
        var state = isMinimized ? "minimized" : "hidden (tray/cloaked)";
        throw new ComputerUseException(
            ComputerUseErrorCodes.WindowMinimized,
            $"Window {label} [{matchedProcess}] hwnd {stillHwnd} is {state}, so it has no frame to capture.",
            "Call cua with method=show (or activate) on that window, then observe / getState again. "
            + "If show fails, call launchApp for the same app.");
    }

    /// <summary>
    /// Explains a failed window lookup by naming what is actually on screen.
    ///
    /// "No visible window matching 'OA'" tells the caller nothing it can act on: the title may be a
    /// typo, the window may be minimized, or the app may simply title itself differently — and the
    /// model has no way to tell which, so it retries near-identical guesses. Reporting the real
    /// titles turns that blind search into a single corrective edit.
    /// </summary>
    private static string DescribeWindowMiss(string title, string? processName)
    {
        // Prefer the dedicated self-chrome code path; this branch only fires if that check was
        // skipped (e.g. an older host) so the miss text still steers away from the mode name.
        if (ComputerUseSelfChrome.IsTarget(title, processName))
        {
            return ComputerUseSelfChrome.RejectionMessage;
        }

        // msedge running with only IME/tip hosts (Sogou_TSF_UI, HintWnd) is not a browser window.
        // Tell the model to launchApp instead of retrying junk titles.
        if (!string.IsNullOrWhiteSpace(processName)
            && ComputerUseLaunchTargets.IsMainProcess(processName, processName)
            && (ComputerUseWindowNoise.IsNoiseTitle(title)
                || ComputerUseBackgroundApps.PreferStayBackground(processName)))
        {
            var hasUseful = false;
            try
            {
                hasUseful = ComputerUseCaptureService.TryFindLargestWindowByProcess(
                    processName!,
                    out _,
                    out _);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }

            if (!hasUseful)
            {
                return $"No usable '{processName}' application window is visible "
                    + $"(title '{title}' is an IME/tip host, not the app). "
                    + "Call cua with method=launchApp and name matching that app "
                    + "(for Edge: launchApp({{ name: \"edge\" }})), or open it once from the taskbar.";
            }
        }

        var asked = string.IsNullOrWhiteSpace(processName)
            ? $"'{title}'"
            : $"'{title}' (process '{processName}')";

        IReadOnlyList<ComputerUseCaptureService.ComputerUseWindowInfo> windows;
        try
        {
            windows = ComputerUseCaptureService.ListVisibleWindows(limit: 25);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"No visible window matches {asked}.";
        }

        if (windows.Count == 0)
        {
            return $"No visible window matches {asked}, and no visible top-level windows were found.";
        }

        // Ranked so the most likely corrections come first: a shared word with the request beats a
        // shared process name, and everything else is still listed so nothing is hidden from the eye.
        var candidates = windows
            .Select(w => new
            {
                w.Title,
                w.ProcessName,
                Score = ScoreWindow(w.Title, w.ProcessName, title, processName)
            })
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .Select(c => string.IsNullOrWhiteSpace(c.ProcessName)
                ? $"\"{c.Title}\""
                : $"\"{c.Title}\" [{c.ProcessName}]");

        return $"No visible window matches {asked}. Visible windows: {string.Join(", ", candidates)}.";
    }

    /// <summary>
    /// Turns a capture failure into a next step that differs per cause.
    ///
    /// The previous hint was one sentence for every case: "raise or un-minimize the window, or capture
    /// the monitor". A minimized window and a compositor that never produced a frame need different
    /// responses, and a caller told the same thing after each attempt simply reissues the same
    /// arguments — which is exactly what the session logs show. Naming the cause and the one action
    /// that follows from it is what stops that loop.
    /// </summary>
    private static string DescribeCaptureRemedy(string title, string? captureFailure)
    {
        // Classification lives in Core so the host and its tests share one rule. Matching the reason
        // strings here as well would let the two lists drift, and a caller told the wrong cause gets
        // the wrong next step.
        var cause = ComputerUseWindowCaptureFailure.Classify(captureFailure);
        return ComputerUseWindowCaptureFailure.Describe(title, cause);
    }

    private static int ScoreWindow(
        string candidateTitle,
        string candidateProcess,
        string wantedTitle,
        string? wantedProcess)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(wantedProcess)
            && ComputerUseWindowQuery.MatchesProcessName(candidateProcess, wantedProcess))
        {
            score += 2;
        }

        // A shared word is the cheapest signal that this is the window the caller meant.
        foreach (var word in wantedTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length >= 2
                && candidateTitle.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                score++;
            }
        }

        return score;
    }

    private Task<CapturedState> CaptureStateAsync(
        bool includeUiTree,
        int maxDepth,
        int maxNodes,
        CancellationToken cancellationToken,
        int? monitorX = null,
        int? monitorY = null,
        ComputerUseObserveTarget? target = null) =>
        RunBoundedUiAutomationAsync(
            () => CaptureState(includeUiTree, maxDepth, maxNodes, monitorX, monitorY, target),
            cancellationToken,
            // Scale the budget with the requested shape; a fixed timeout punished big reads by design.
            includeUiTree ? UiaCallTimeoutFor(maxNodes) : null);

    private TimeSpan UiaCallTimeout => _settings.UiaCallTimeoutMs > 0
        ? TimeSpan.FromMilliseconds(_settings.UiaCallTimeoutMs)
        : TimeSpan.FromSeconds(5);

    /// <summary>
    /// Timeout for one accessibility read, scaled by how much of the tree was requested.
    ///
    /// A fixed budget punished exactly the applications that need a big read: a WebView2 shell pays a
    /// provider round trip per node, so 400 nodes overran five seconds while a 40-node native tree
    /// finished instantly. Scaling with the requested node count keeps the small reads as fast as
    /// they were and stops the large ones from failing by construction.
    /// </summary>
    private TimeSpan UiaCallTimeoutFor(int requestedNodes)
    {
        // The rule lives in Core so the host and its tests cannot drift apart; see
        // ComputerUseUiaBudget.TimeoutFor for why the outer budget may never exceed the backend's.
        return TimeSpan.FromMilliseconds(
            ComputerUseUiaBudget.TimeoutFor(requestedNodes, _settings.UiaCallTimeoutMs));
    }

    private async Task<T> RunBoundedUiAutomationAsync<T>(
        Func<T> action,
        CancellationToken cancellationToken)
        => await RunBoundedUiAutomationAsync(action, cancellationToken, null).ConfigureAwait(false);

    private async Task<T> RunBoundedUiAutomationAsync<T>(
        Func<T> action,
        CancellationToken cancellationToken,
        TimeSpan? timeoutOverride)
    {
        if (!await _uiaSlots.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new ComputerUseException(
                ComputerUseErrorCodes.UiaTimeout,
                "Windows UI Automation is unavailable because prior providers are still unresponsive.");
        }

        var task = Task.Run(action, CancellationToken.None);
        _ = task.ContinueWith(
            _ => _uiaSlots.Release(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var timeout = timeoutOverride ?? UiaCallTimeout;
        try
        {
            return await task
                .WaitAsync(timeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new ComputerUseException(
                ComputerUseErrorCodes.UiaTimeout,
                $"Windows UI Automation did not respond within {(int)timeout.TotalSeconds} seconds.");
        }
    }

    private async Task<ComputerUseObservation> BuildObservationAsync(
        CapturedState? state,
        CancellationToken cancellationToken,
        string? appliedAction = null,
        string? usedElementId = null,
        int? resolvedX = null,
        int? resolvedY = null,
        string? resolvedVia = null,
        string? disturbanceLevel = null,
        bool? backgroundInput = null,
        bool? screenChanged = null,
        string? stepStatus = null,
        bool? stepDone = null)
    {
        var sessionId = runContextAccessor.Current?.SessionId;
        var runId = runContextAccessor.Current?.RunId;
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(runId))
        {
            throw new ComputerUseException(
                "invalid_args",
                "Computer Use requires an active agent run context.");
        }

        if (state is null)
        {
            // Keyboard-only action with screenshot suppression: reuse the previous frame geometry
            // so the model can keep chaining keystrokes without a redundant observation round trip.
            var previous = _latestFrame;
            if (previous is null)
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.StaleFrame,
                    "No previous frame is available; call cua getState.");
            }

            return new ComputerUseObservation(
                previous.FrameId,
                Screenshot: null,
                previous.Left,
                previous.Top,
                previous.Width,
                previous.Height,
                previous.DpiScale,
                previous.CursorX,
                previous.CursorY,
                previous.ForegroundWindowTitle,
                previous.ForegroundProcessName,
                "[]",
                previous.ImageWidth,
                previous.ImageHeight,
                appliedAction,
                usedElementId,
                resolvedX,
                resolvedY,
                resolvedVia,
                // Reuse the space the previous frame was captured in. Deriving it from the incoming
                // state dereferenced null on this path, which exists precisely because state is null.
                CoordinateSpace: previous.CoordinateSpace,
                DisturbanceLevel: disturbanceLevel,
                BackgroundInput: backgroundInput,
                ScreenChanged: screenChanged,
                StepStatus: stepStatus,
                StepDone: stepDone);
        }

        var frameId = $"frame_{Guid.NewGuid():N}";
        var extension = state.Desktop.MimeType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase)
            ? ".jpg"
            : ".png";
        var screenshot = imageAttachmentStore.SaveByteFrame(
            sessionId,
            $"{frameId}{extension}",
            state.Desktop.MimeType,
            state.Desktop.ImageBytes);
        // Frame screenshots accumulate one file per observation; trim old ones opportunistically.
        await attachmentPruner.PruneAsync(sessionId, cancellationToken).ConfigureAwait(false);
        ulong? signature = captureService.TryCaptureSignatureRect(
            state.Desktop.Left,
            state.Desktop.Top,
            state.Desktop.Width,
            state.Desktop.Height,
            out var sampled)
            ? sampled
            : null;
        var elements = ComputerUseElementDrift.Index(state.Ui.Json);
        _latestFrame = new FrameState(
            frameId,
            sessionId,
            runId,
            state.Desktop.Left,
            state.Desktop.Top,
            state.Desktop.Width,
            state.Desktop.Height,
            state.Desktop.Width,
            state.Desktop.Height,
            state.Desktop.ImageWidth,
            state.Desktop.ImageHeight,
            state.Desktop.DpiScale,
            state.Desktop.CursorX,
            state.Desktop.CursorY,
            state.Ui.ForegroundWindowTitle,
            state.Ui.ForegroundProcessName,
            state.Ui.ForegroundWindowHandle,
            DateTimeOffset.UtcNow,
            state.Ui.Token,
            state.Ui.ElementIds,
            state.ObserveTarget,
            ComputerUseCoordinateSpaces.Describe(state.ObserveTarget),
            // This path always captured a picture, so the frame's coordinates describe an image the
            // caller received. The default already says so; stated explicitly because the field's
            // meaning is "the model has seen this picture", not "a capture was attempted".
            HasScreenshot: true,
            TargetWindowHandle: state.TargetWindowHandle,
            Elements: elements,
            Signature: signature);
        if (signature is ulong deliveredSignature && _latestFrame is { } deliveredFrame)
        {
            _delivered = new DeliveredFrame
            {
                Frame = deliveredFrame,
                Screenshot = screenshot,
                UiTreeJson = state.Ui.Json,
                Signature = deliveredSignature,
                VerifiedAt = DateTimeOffset.UtcNow,
                UiTreeError = state.UiTreeError,
                UiTreePartial = state.UiTreePartial,
                CaptureVia = state.Desktop.Via
            };
        }

        return new ComputerUseObservation(
            frameId,
            screenshot,
            state.Desktop.Left,
            state.Desktop.Top,
            state.Desktop.Width,
            state.Desktop.Height,
            state.Desktop.DpiScale,
            state.Desktop.CursorX,
            state.Desktop.CursorY,
            state.Ui.ForegroundWindowTitle,
            state.Ui.ForegroundProcessName,
            state.Ui.Json,
            state.Desktop.ImageWidth,
            state.Desktop.ImageHeight,
            appliedAction,
            usedElementId,
            resolvedX,
            resolvedY,
            resolvedVia,
            CoordinateSpace: ComputerUseCoordinateSpaces.Describe(state.ObserveTarget),
            CaptureVia: state.Desktop.Via,
            UiTreeError: state.UiTreeError,
            UiTreePartial: state.UiTreePartial,
            DisturbanceLevel: disturbanceLevel,
            BackgroundInput: backgroundInput,
            ScreenChanged: screenChanged,
            StepStatus: stepStatus,
            StepDone: stepDone);
    }

    /// <summary>
    /// Returns the previous snapshot when the observed rectangle still hashes to the delivered
    /// signature. Cursor-relative frames are reused only while the pointer is still inside them.
    /// </summary>
    private ComputerUseObservation? TryReuseUnchanged(ComputerUseObserveTarget? target)
    {
        var delivered = _delivered;
        var frame = _latestFrame;
        if (delivered is null || frame is null || !ReferenceEquals(delivered.Frame, frame))
        {
            return null;
        }

        if (!ComputerUseFrameReuse.SameTarget(frame.ObserveTarget, frame.TargetWindowHandle, target))
        {
            return null;
        }

        if (frame.ObserveTarget is null)
        {
            ComputerUseDisplayState display;
            try
            {
                display = captureService.ProbeAt(frame.Left, frame.Top);
            }
            catch (InvalidOperationException)
            {
                return null;
            }

            if (!ComputerUseFrameFreshness.ContainsPoint(
                    frame.Left,
                    frame.Top,
                    frame.Width,
                    frame.Height,
                    display.CursorX,
                    display.CursorY))
            {
                return null;
            }
        }

        if (!captureService.TryCaptureSignatureRect(
                frame.Left,
                frame.Top,
                frame.Width,
                frame.Height,
                out var sampled)
            || !ComputerUseFrameReuse.ShouldReuse(
                frame.Signature,
                sampled,
                delivered.VerifiedAt,
                DateTimeOffset.UtcNow))
        {
            return null;
        }

        delivered.VerifiedAt = DateTimeOffset.UtcNow;
        return ObservationFromDelivered(
            delivered,
            appliedAction: null,
            usedElementId: null,
            resolvedX: null,
            resolvedY: null,
            resolvedVia: null,
            disturbanceLevel: null,
            backgroundInput: null,
            screenChanged: false,
            frameUnchanged: true,
            stepStatus: null,
            stepDone: null);
    }

    /// <summary>
    /// Rebuilds an observation from the picture already delivered. No new file is written.
    /// The screenshot is left off when <paramref name="frameUnchanged"/> is set, so the model is
    /// not charged for the same image twice; the tree is kept so element ids survive history trimming.
    /// </summary>
    private ComputerUseObservation ObservationFromDelivered(
        DeliveredFrame delivered,
        string? appliedAction,
        string? usedElementId,
        int? resolvedX,
        int? resolvedY,
        string? resolvedVia,
        string? disturbanceLevel,
        bool? backgroundInput,
        bool? screenChanged,
        bool? frameUnchanged,
        string? stepStatus,
        bool? stepDone)
    {
        var frame = delivered.Frame;
        return new ComputerUseObservation(
            frame.FrameId,
            frameUnchanged == true ? null : delivered.Screenshot,
            frame.Left,
            frame.Top,
            frame.Width,
            frame.Height,
            frame.DpiScale,
            frame.CursorX,
            frame.CursorY,
            frame.ForegroundWindowTitle,
            frame.ForegroundProcessName,
            delivered.UiTreeJson,
            frame.ImageWidth,
            frame.ImageHeight,
            appliedAction,
            usedElementId,
            resolvedX,
            resolvedY,
            resolvedVia,
            CoordinateSpace: frame.CoordinateSpace,
            CaptureVia: delivered.CaptureVia,
            UiTreeError: delivered.UiTreeError,
            UiTreePartial: delivered.UiTreePartial,
            DisturbanceLevel: disturbanceLevel,
            BackgroundInput: backgroundInput,
            ScreenChanged: screenChanged,
            FrameUnchanged: frameUnchanged,
            StepStatus: stepStatus,
            StepDone: stepDone);
    }
}
