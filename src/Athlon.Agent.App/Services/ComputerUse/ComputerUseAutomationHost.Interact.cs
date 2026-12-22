using System.Security.Cryptography;
using System.Windows.Automation;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>Pointer, keyboard and element-native interactions.</summary>
public sealed partial class ComputerUseAutomationHost
{
    public async Task<ComputerUseObservation> InteractAsync(
        ComputerUseInteractRequest request,
        CancellationToken cancellationToken = default)
    {
        using var linked = LinkWithAbort(cancellationToken);
        var operationToken = linked.Token;
        await _operationGate.WaitAsync(operationToken).ConfigureAwait(false);
        // Declared outside try so finally can skip KeepAgentInForeground after system input.
        var usedSystemInput = false;
        try
        {
            var run = runContextAccessor.Current
                ?? throw new ComputerUseException(
                    "invalid_args",
                    "Computer Use requires an active agent run context.");
            var frame = _latestFrame;
            if (frame is null
                || !string.Equals(request.FrameId, frame.FrameId, StringComparison.Ordinal)
                || !string.Equals(run.SessionId, frame.SessionId, StringComparison.Ordinal)
                || !string.Equals(run.RunId, frame.RunId, StringComparison.Ordinal))
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.StaleFrame,
                    "The desktop changed or this frame is not current.");
            }

            // The frame records the space its pixels were described in. Acting on it while assuming
            // another space is how a run clicked somewhere plausible and still reported "succeeded":
            // window pixels were reinterpreted as desktop pixels, so every coordinate shifted.
            var frameSpace = frame.CoordinateSpace ?? ComputerUseCoordinateSpaces.WindowPixels;
            var assumedSpace = ComputerUseCoordinateSpaces.Describe(frame.ObserveTarget);
            if (!ComputerUseCoordinateSpaces.IsCompatible(frameSpace, assumedSpace))
            {
                ForgetFrame();
                throw new ComputerUseException(
                    ComputerUseErrorCodes.CoordinateSpaceChanged,
                    $"This frame describes {frameSpace} but the coordinates were about to be applied "
                    + $"as {assumedSpace}. Call cua with method=getState to get a frame whose units "
                    + "match its coordinates.");
            }

            if (!ComputerUseFrameFreshness.IsWithinAge(frame.CreatedAt, DateTimeOffset.UtcNow))
            {
                ForgetFrame();
                throw new ComputerUseException(
                    ComputerUseErrorCodes.StaleFrame,
                    "The observation expired.");
            }

            var hasElementId = !string.IsNullOrWhiteSpace(request.ElementId);
            if (hasElementId
                && !frame.ElementIds.Contains(request.ElementId!, StringComparer.Ordinal))
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.UnknownElement,
                    $"Unknown element_id '{request.ElementId}' for frame '{request.FrameId}'.");
            }

            var hasImagePoint = request.ImageX is not null && request.ImageY is not null;
            var hasPhysicalPoint = request.X is not null && request.Y is not null;
            var isPointerAction = ComputerUseActionKinds.IsPointerAction(request.Action);
            if (isPointerAction
                && !hasElementId
                && !hasImagePoint
                && !hasPhysicalPoint)
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.InvalidArgs,
                    $"{request.Action} requires element_id, image_x/image_y, or physical x/y coordinates.");
            }

            // A pointer action aimed at pixels the caller never saw is a guess. This happens after a
            // keyboard-only action reused the previous geometry while suppressing its screenshot: the
            // frame still carries image coordinates, but no picture was delivered, so nothing anchors
            // those numbers to what is on screen. Reporting the missing picture is actionable;
            // clicking anyway is the "plausible but wrong" failure the stale-frame work exists to end.
            if (isPointerAction && (hasImagePoint || hasPhysicalPoint) && !frame.HasScreenshot)
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.ScreenshotRequired,
                    $"{request.Action} targets pixels, but the current frame was captured without a "
                    + "screenshot, so those coordinates have no picture to refer to.",
                    "Call cua with method=getState (or screenshot) to capture a frame, then repeat "
                    + "the action with coordinates from that image.");
            }

            if (hasImagePoint)
            {
                EnsureImagePointInFrame(
                    request.ImageX!.Value,
                    request.ImageY!.Value,
                    frame.ImageWidth,
                    frame.ImageHeight,
                    "image_x/image_y");
            }

            if (request.EndImageX is int endImageX && request.EndImageY is int endImageY)
            {
                EnsureImagePointInFrame(
                    endImageX,
                    endImageY,
                    frame.ImageWidth,
                    frame.ImageHeight,
                    "end_image_x/end_image_y");
            }

            var useImageForPointer = isPointerAction
                && ComputerUsePointerTargetPolicy.PreferImagePoint(hasElementId, hasImagePoint);
            var useElementForPointer = isPointerAction
                && ComputerUsePointerTargetPolicy.PreferElementClickablePoint(hasElementId, hasImagePoint);
            // Typing still focuses via element when available, even if image coords were also sent.
            var useElementForTyping = !isPointerAction
                && hasElementId
                && request.Action is "type_text" or "key" or "hotkey";

            // Pre-action telemetry: which channel the arguments imply before any UIA probe. The
            // element-native attempt can upgrade this, so `actualStrategy` tracks what really ran.
            var resolveStrategy = ComputerUseResolveStrategyClassifier.Classify(
                isPointerAction,
                hasElementId,
                hasImagePoint,
                hasPhysicalPoint);
            var actualStrategy = resolveStrategy;
            // Set inside the overlay-hidden closure, then read by the audit log and observation.
            var usedElementNative = false;
            // True when the action reached the target through posted window messages instead of the
            // system input queue, i.e. without borrowing the foreground.
            var usedBackgroundInput = false;

            int resolvedX = 0;
            int resolvedY = 0;
            int? resolvedEndX = request.EndX;
            int? resolvedEndY = request.EndY;
            string? usedElementId = useElementForPointer || useElementForTyping
                ? request.ElementId
                : null;

            var overlayHiddenAt = ComputerUseTiming.Stamp();
            var phaseTimings = new ComputerUsePhaseTimings();
            // Signature of the observed rectangle, taken before input on every path including
            // element-native. Compared after settle so an unchanged target does not become a new JPEG.
            ulong? beforeSignature = null;
            var screenUnchanged = false;
            var result = await captureGate.RunHiddenFromCaptureAsync(async ct =>
            {
                // ct is already linked to the turn + Abort token via operationToken.
                ct.ThrowIfCancellationRequested();
                phaseTimings.OverlayHideMs = ComputerUseTiming.ElapsedMs(overlayHiddenAt);
                // Validate against the observed monitor, not wherever the cursor drifted.
                var monitorX = frame.Left + Math.Max(0, frame.Width / 2);
                var monitorY = frame.Top + Math.Max(0, frame.Height / 2);
                var currentDisplay = captureService.ProbeAt(monitorX, monitorY);
                var currentForeground = await RunBoundedUiAutomationAsync(
                    uiBackend.GetForegroundWindowIdentity,
                    ct).ConfigureAwait(false);
                // Window- and monitor-targeted frames intentionally point somewhere other than the
                // cursor monitor, so the cursor-relative freshness gates are skipped for them.
                // Cursor-monitor frames need freshness against wherever the pointer is; window- and
                // monitor-targeted frames (including hwnd-only) deliberately do not.
                if (ComputerUseFrameFreshness.RequiresCursorRelativeGates(frame.ObserveTarget is not null)
                    && !ComputerUseFrameFreshness.MatchesMonitor(
                        frame.Left,
                        frame.Top,
                        frame.Width,
                        frame.Height,
                        currentDisplay.Left,
                        currentDisplay.Top,
                        currentDisplay.Width,
                        currentDisplay.Height))
                {
                    ForgetFrame();
                    throw new ComputerUseException(
                        ComputerUseErrorCodes.WindowChanged,
                        "The visible desktop changed since observation.");
                }

                if (ComputerUseFrameFreshness.RequiresCursorRelativeGates(frame.ObserveTarget is not null)
                    && !ComputerUseFrameFreshness.MatchesForegroundWindow(
                        frame.ForegroundWindowHandle,
                        currentForeground.Handle,
                        frame.ForegroundProcessName,
                        currentForeground.ProcessName))
                {
                    ForgetFrame();
                    throw new ComputerUseException(
                        ComputerUseErrorCodes.WindowChanged,
                        $"The foreground window changed since observation (observed "
                        + $"'{DescribeWindow(frame.ForegroundProcessName, frame.ForegroundWindowHandle)}', now "
                        +                         $"'{DescribeWindow(currentForeground.ProcessName, currentForeground.Handle)}').");
                }

                await GuardBeforeActionAsync(request, frame, ct).ConfigureAwait(false);
                beforeSignature = SampleFrameSignature();

                var x = 0;
                var y = 0;
                int? endX = null;
                int? endY = null;

                // Element-native channel: when only an element_id was supplied and the action has a
                // native form, drive the control through its own UI Automation pattern. The pointer
                // never moves, so the user's cursor is untouched. Falls through to coordinate input
                // when the control exposes no usable pattern.
                usedElementNative = await TryRunElementNativeAsync(
                    request,
                    frame.UiToken,
                    hasElementId,
                    hasImagePoint,
                    hasPhysicalPoint,
                    isPointerAction,
                    ct).ConfigureAwait(false);
                if (usedElementNative)
                {
                    actualStrategy = ComputerUseResolveStrategy.ElementNative;
                    // Native actions change layout too (Invoke navigates), so settle before capturing.
                    return await SettleAndCaptureAsync().ConfigureAwait(false);
                }

                // set_value / select_text must not fall through to typing or clicking: that would
                // silently change the channel and report success for the wrong operation.
                if (!usedElementNative
                    && ComputerUseActionKinds.IsHardNativeOnlyAction(request.Action)
                    && hasElementId
                    && !hasImagePoint)
                {
                    throw new ComputerUseException(
                        ComputerUseElementActionErrors.PatternUnavailable,
                        $"Element '{request.ElementId}' does not expose a UI Automation pattern for "
                        + $"{request.Action}.",
                        "Re-read getState and pick a control that supports the action, or use click/"
                        + "typeText on coordinates if you intentionally want a lower-level channel.");
                }

                if ((useElementForPointer || useElementForTyping || request.Action == "invoke")
                    && hasElementId)
                {
                    // Resolve the click point after the overlay is hidden so focus/geometry are stable.
                    var uiToken = frame.UiToken;
                    var elementId = request.ElementId!;
                    var point = await RunBoundedUiAutomationAsync(
                        () => uiBackend.TryGetClickablePoint(uiToken, elementId, out var px, out var py)
                            ? new ClickPoint(px, py)
                            : null,
                        ct).ConfigureAwait(false);
                    if (point is null)
                    {
                        _latestFrame = null;
                        throw new ComputerUseException(
                            ComputerUseErrorCodes.ElementGone,
                            $"Element '{request.ElementId}' no longer has a clickable point.");
                    }

                    x = point.X;
                    y = point.Y;
                }
                else if (isPointerAction)
                {
                    if (useImageForPointer)
                    {
                        (x, y) = ComputerUseCoordinateMapper.ImageToPhysical(
                            request.ImageX!.Value,
                            request.ImageY!.Value,
                            frame.Left,
                            frame.Top,
                            frame.CaptureWidth,
                            frame.CaptureHeight,
                            frame.ImageWidth,
                            frame.ImageHeight);
                    }
                    else
                    {
                        x = request.X!.Value;
                        y = request.Y!.Value;
                    }

                    if (!ComputerUseFrameFreshness.ContainsPoint(
                            frame.Left,
                            frame.Top,
                            frame.Width,
                            frame.Height,
                            x,
                            y))
                    {
                        _latestFrame = null;
                        throw new ComputerUseException(
                            "off_monitor",
                            "Coordinates are outside the observed monitor.");
                    }
                }

                if (request.Action == "drag")
                {
                    (endX, endY) = ResolveDragEnd(request, frame);
                    if (!ComputerUseFrameFreshness.ContainsPoint(
                            frame.Left,
                            frame.Top,
                            frame.Width,
                            frame.Height,
                            endX.Value,
                            endY.Value))
                    {
                        _latestFrame = null;
                        throw new ComputerUseException(
                            "off_monitor",
                            "Drag destination coordinates are outside the observed monitor.");
                    }
                }

                resolvedX = x;
                resolvedY = y;
                resolvedEndX = endX;
                resolvedEndY = endY;

                // Burn the frame only after freshness checks pass so false stale checks can retry.
                //
                // Layout-neutral actions (typing, single keys, scrolling) are the exception: they
                // deliberately return no screenshot to save tokens, and BuildObservationAsync then
                // reuses the previous frame's geometry so the model can chain keystrokes. Burning the
                // frame here meant that reuse found nothing, so every second type_text died with
                // "stale_frame: No previous frame is available" — which is exactly how a run ended
                // up reporting Done while leaving the composer empty.
                if (!IsLayoutNeutralAction(request.Action))
                {
                    _latestFrame = null;
                }

                // Everything from here moves the real pointer, types into an application, or scrolls
                // it. A user who paused has taken the desktop back; that is a handover, not a
                // refusal, so park until they resume instead of failing the action. Throwing made
                // the model read a temporary pause as "not allowed" and re-plan the step.
                //
                // Every action waits, not only pointer ones: pausing used to protect clicks while a
                // paused run kept typing and scrolling into whatever the user was doing. The wait
                // runs before the indicator so a paused run never looks like it is about to act.
                if (pointerGate is not null)
                {
                    await pointerGate.WaitWhileSuspendedAsync(ct).ConfigureAwait(false);
                }

                await ShowActivityHintAsync(request, frame, hasElementId, x, y, ct).ConfigureAwait(false);

                // beforeSignature was taken before the element-native attempt. The coordinate path
                // must not sample again after a click that already ran; element-native returns
                // earlier and never reaches here.
                ct.ThrowIfCancellationRequested();
                var inputStarted = ComputerUseTiming.Stamp();
                try
                {
                    // Level 1: the caller asked for the real system queue. Do not post, and do not
                    // report background_input just because PreferBackgroundInput is on.
                    var forceSystem = request.ForceSystemInput;
                    var targetHwnd = frame.TargetWindowHandle;
                    var wantBackground = !forceSystem
                        && _settings.PreferBackgroundInput
                        && frame.ObserveTarget is not null
                        && targetHwnd != 0;

                    if (wantBackground && !inputService.SupportsBackgroundInput)
                    {
                        // Without the helper, PreferBackgroundInput used to fall through to SendInput
                        // while still looking like Level 4. Refuse instead of lying.
                        throw new ComputerUseException(
                            ComputerUseErrorCodes.BackgroundInputUnavailable,
                            "Window-directed background input needs the Computer Use helper.",
                            "Deploy Athlon.Agent.CuaHelper, or enable system input in settings and "
                            + "pass useSystemInput: true for this call.");
                    }

                    var posted = wantBackground
                        && await inputService.TryExecuteBackgroundAsync(
                            targetHwnd,
                            request.Action == "invoke" ? "click" : request.Action,
                            x,
                            y,
                            request.Text,
                            request.Key,
                            ct).ConfigureAwait(false);
                    usedBackgroundInput = posted;

                    if (!posted)
                    {
                        // SendInput activates whatever sits under the cursor (Edge, games, …). With
                        // BlockSystemInput on, that Level 1 fallthrough used to fire anyway after a
                        // refused PostMessage — which is exactly how a "background" Edge run stole
                        // the foreground. Refuse here so the model escalates via invoke/setValue or
                        // an explicit useSystemInput instead of quietly yanking focus.
                        if (!forceSystem && _settings.BlockSystemInput)
                        {
                            throw new ComputerUseException(
                                ComputerUseErrorCodes.SystemInputBlocked,
                                wantBackground
                                    ? "The target ignored background window input, and system input is disabled."
                                    : "System pointer/keyboard input is disabled in Computer Use settings.",
                                "Prefer invoke/setValue on an elementId, or backgroundClick/backgroundText. "
                                + "Enable system input in Computer Use settings (allow system mouse/keyboard) "
                                + "and pass useSystemInput:true when the app must take the foreground.");
                        }

                        await ExecuteSystemInputAsync(
                            request,
                            targetHwnd,
                            x,
                            y,
                            endX,
                            endY,
                            useElementForTyping,
                            ct).ConfigureAwait(false);
                        usedSystemInput = true;
                    }

                    if (request.Action == "invoke" && !usedElementNative)
                    {
                        actualStrategy = ComputerUseResolveStrategy.ElementPoint;
                    }
                }
                catch (ComputerUseException)
                {
                    // Policy refusals (system input blocked, background unavailable, …) must keep
                    // their code so the model escalates correctly instead of retrying getState.
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The frame was already burned and the desktop may be half-applied, so the caller
                    // must re-observe instead of retrying against the frame it thought was current.
                    throw new ComputerUseException(
                        "cua.input_not_delivered",
                        $"Input was not delivered: {ex.Message}",
                        "The observation is void. Call cua with method=getState, then act on the new snapshot.");
                }

                phaseTimings.InputMs = ComputerUseTiming.ElapsedMs(inputStarted);
                return await SettleAndCaptureAsync().ConfigureAwait(false);

                // Shared tail for both channels: wait for the desktop to stop changing, then decide
                // whether a screenshot is worth the tokens. Declared as a local function so the
                // element-native early return and the coordinate path settle identically.
                async Task<CapturedState?> SettleAndCaptureAsync()
                {
                    // Honour Stop: abort settle/capture instead of finishing a multi-second observation
                    // after the user cancelled. The frame was already burned before input; a cancelled
                    // half-action must not be retried against it (stale_frame on the next call).
                    ct.ThrowIfCancellationRequested();
                    var settleStarted = ComputerUseTiming.Stamp();
                    try
                    {
                        await ComputerUsePostActionSettler.WaitForStableAsync(
                            _ => Task.FromResult(captureService.CaptureSignatureAt(monitorX, monitorY)),
                            ct,
                            minimumSamples: IsLayoutNeutralAction(request.Action)
                                ? _settings.SettleKeyboardMinimumSamples
                                : _settings.SettleMinimumSamples,
                            maxSamples: _settings.SettleMaxSamples,
                            sampleInterval: TimeSpan.FromMilliseconds(_settings.SettleSampleIntervalMs),
                            requiredConsecutiveMatches: _settings.SettleRequiredConsecutiveMatches)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Stability probing is an optimization. Preserve the previous safe delay
                        // when a display driver cannot provide sampled pixels.
                        await Task.Delay(_settings.SettleFallbackDelayMs, ct)
                            .ConfigureAwait(false);
                    }

                    phaseTimings.SettleMs = ComputerUseTiming.ElapsedMs(settleStarted);
                    ct.ThrowIfCancellationRequested();

                    // Keyboard-only actions do not reflow the window, so skipping their screenshot saves
                    // tokens — but it also hid a silent failure: the frame was burned and the action
                    // reported success while the composer stayed empty. Default off; callers that
                    // measured the token cost can still opt in.
                    if (_settings.SkipScreenshotForKeyboardActions
                        && request.Action is "type_text" or "key" or "hotkey")
                    {
                        return null;
                    }

                    // Nothing visibly changed inside the observed rectangle: do not encode another
                    // JPEG. The caller reports step_status=unchanged and keeps the previous picture.
                    // When the coordinate path already burned _latestFrame, the delivered picture is
                    // what gets restored — a matching signature is not a missing frame.
                    var afterSignature = SampleFrameSignature();
                    if (beforeSignature is { } previous && afterSignature == previous)
                    {
                        // Soft post often returns true while CEF/Steam/games ignore WM_*: pixels stay
                        // put. Escalate once to real system input so "control the desktop" does not
                        // stop at a polite no-op.
                        if (usedBackgroundInput
                            && !request.ForceSystemInput
                            && !_settings.BlockSystemInput
                            && _settings.AutoEscalateUnchangedBackground
                            && frame.TargetWindowHandle != 0)
                        {
                            await ExecuteSystemInputAsync(
                                request,
                                frame.TargetWindowHandle,
                                x,
                                y,
                                endX,
                                endY,
                                useElementForTyping,
                                ct).ConfigureAwait(false);
                            usedBackgroundInput = false;
                            usedSystemInput = true;

                            try
                            {
                                await Task.Delay(
                                        IsLayoutNeutralAction(request.Action)
                                            ? Math.Min(80, _settings.SettleFallbackDelayMs)
                                            : Math.Min(200, _settings.SettleFallbackDelayMs),
                                        ct)
                                    .ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }

                            afterSignature = SampleFrameSignature();
                        }

                        if (beforeSignature is { } still && afterSignature == still)
                        {
                            if (_delivered is not null)
                            {
                                screenUnchanged = true;
                                return null;
                            }

                            if (_latestFrame is not null)
                            {
                                return null;
                            }
                        }
                    }

                    // Return a fresh screenshot + frame only. A shallow post-action UI tree pushed
                    // models onto coarse element_id clicks; prefer image_x/image_y next, and
                    // computer_observe when a full tree is needed.
                    //
                    // Capture the same target the frame was observed from. Falling back to the
                    // cursor monitor here changed the coordinate space mid-run: a window-targeted
                    // frame reports the window rect, but the post-action frame reported the whole
                    // virtual desktop, so image coordinates the model already had suddenly meant
                    // something else and clicks landed on the wrong window.
                    var captureStarted = ComputerUseTiming.Stamp();
                    var captured = await CaptureStateAsync(
                        includeUiTree: false,
                        maxDepth: 1,
                        maxNodes: 1,
                        ct,
                        monitorX,
                        monitorY,
                        frame.ObserveTarget).ConfigureAwait(false);
                    phaseTimings.CaptureMs = ComputerUseTiming.ElapsedMs(captureStarted);
                    return captured;
                }
            }, operationToken).ConfigureAwait(false);

            phaseTimings.TotalMs = ComputerUseTiming.ElapsedMs(overlayHiddenAt);

            var disturbance = ComputerUseDisturbancePolicy.ForInteraction(
                request.ForceSystemInput || usedSystemInput);
            if (!usedSystemInput && (usedElementNative || usedBackgroundInput))
            {
                disturbance = ComputerUseDisturbanceLevel.Level4WindowTargeted;
            }

            var viaWire = request.Action == "invoke" && !usedElementNative && !usedBackgroundInput
                ? "coordinate_fallback"
                : ComputerUseResolveStrategyClassifier.ToWireValue(actualStrategy);

            operationToken.ThrowIfCancellationRequested();
            await auditLog.WriteAsync(
                "cua",
                new
                {
                    request.Action,
                    request.FrameId,
                    request.ElementId,
                    used_element_id = usedElementId,
                    used_image_point = useImageForPointer,
                    // Element-native actions never resolve a coordinate, so report null rather than a
                    // misleading 0,0 in the audit trail.
                    resolved_x = usedElementNative ? (int?)null : resolvedX,
                    resolved_y = usedElementNative ? (int?)null : resolvedY,
                    end_x = resolvedEndX,
                    end_y = resolvedEndY,
                    resolved_via = viaWire,
                    background_input = usedBackgroundInput,
                    level = ComputerUseDisturbancePolicy.ToWireValue(disturbance),
                    force_system_input = request.ForceSystemInput || usedSystemInput,
                    auto_escalated = usedSystemInput && !request.ForceSystemInput,
                    target_hwnd = (long)frame.TargetWindowHandle,
                    foreground_window = result?.Ui.ForegroundWindowTitle ?? frame.ForegroundWindowTitle,
                    timings = phaseTimings.ToPayload()
                },
                operationToken).ConfigureAwait(false);

            var writeConfirmed = usedElementNative
                && request.Action is "set_value" or "type_text";
            if (screenUnchanged && _delivered is { } delivered)
            {
                if (_latestFrame is null)
                {
                    _latestFrame = delivered.Frame;
                }

                delivered.VerifiedAt = DateTimeOffset.UtcNow;
                // A verified value write can leave the sparse pixel hash unchanged (one caret, or
                // text the grid missed). step_done is that read-back, so it must not be reported
                // as "the action did not land".
                return ObservationFromDelivered(
                    delivered,
                    appliedAction: request.Action,
                    usedElementId: usedElementId,
                    resolvedX: usedElementNative ? null : resolvedX,
                    resolvedY: usedElementNative ? null : resolvedY,
                    resolvedVia: viaWire,
                    disturbanceLevel: ComputerUseDisturbancePolicy.ToWireValue(disturbance),
                    backgroundInput: usedBackgroundInput || usedElementNative,
                    screenChanged: writeConfirmed ? null : false,
                    frameUnchanged: true,
                    stepStatus: writeConfirmed
                        ? ComputerUseStepStatus.Settled
                        : ComputerUseStepStatus.Unchanged,
                    stepDone: writeConfirmed ? true : false);
            }

            var screenChanged = result is not null;
            return await BuildObservationAsync(
                result,
                operationToken,
                appliedAction: request.Action,
                usedElementId: usedElementId,
                resolvedX: usedElementNative ? null : resolvedX,
                resolvedY: usedElementNative ? null : resolvedY,
                resolvedVia: viaWire,
                disturbanceLevel: ComputerUseDisturbancePolicy.ToWireValue(disturbance),
                backgroundInput: usedBackgroundInput || usedElementNative,
                screenChanged: screenChanged ? true : null,
                stepStatus: screenChanged ? ComputerUseStepStatus.Settled : null,
                stepDone: screenChanged && writeConfirmed ? true : null)
                .ConfigureAwait(false);

            ulong? SampleFrameSignature() =>
                captureService.TryCaptureSignatureRect(
                    frame.Left,
                    frame.Top,
                    frame.Width,
                    frame.Height,
                    out var signature)
                    ? signature
                    : null;
        }
        finally
        {
            // System input leaves the target in front on purpose (Steam, games, CEF). Yanking Athlon
            // back mid-task undoes the activate and makes the next click miss.
            if (!usedSystemInput)
            {
                KeepAgentInForeground();
            }

            _operationGate.Release();
        }
    }

    /// <summary>
    /// Activates the observed target (when known) then drives the real mouse/keyboard queue.
    /// Shared by the post-refused fallthrough and the unchanged-frame auto-escalation path.
    /// </summary>
    private async Task ExecuteSystemInputAsync(
        ComputerUseInteractRequest request,
        nint targetHwnd,
        int x,
        int y,
        int? endX,
        int? endY,
        bool useElementForTyping,
        CancellationToken ct)
    {
        if (targetHwnd != 0)
        {
            ComputerUseAgentForeground.BringHandleToFront(targetHwnd);
        }

        if (useElementForTyping)
        {
            await inputService.ExecuteAsync(
                "click",
                x,
                y,
                null,
                null,
                null,
                null,
                0,
                ct).ConfigureAwait(false);
        }

        var systemAction = request.Action == "invoke" ? "click" : request.Action;
        await inputService.ExecuteAsync(
            systemAction,
            x,
            y,
            endX,
            endY,
            request.Text,
            request.Key,
            request.ScrollDelta,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Actions that do not reflow the window: typing, single keys, and scrolling. These keep the
    /// short settle budget because a stable verdict arrives much sooner.
    /// </summary>
    private static bool IsLayoutNeutralAction(string action) =>
        ComputerUseActionKinds.IsLayoutNeutralAction(action);

    /// <summary>
    /// Releases anything a held-input action left down. Deliberately bypasses the frame validation:
    /// cleanup runs after a failure or cancellation, exactly when no valid frame exists any more.
    /// </summary>
    public async Task ReleaseInputsAsync(CancellationToken cancellationToken = default)
    {
        // Always attempt a gate-free abort first so Stop is not blocked by Interact holding the gate.
        try
        {
            inputService.Abort();
        }
        catch (Exception)
        {
            // Fall through to ExecuteAsync release below.
        }

        var entered = false;
        try
        {
            // Prefer not to stall cleanup behind a long settle; zero wait if the gate is free.
            entered = await _operationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (!entered)
            {
                // Interact still owns the gate; Abort already cancelled it and released held input.
                ForgetFrame();
                return;
            }

            await inputService.ExecuteAsync(
                "release_inputs",
                0,
                0,
                null,
                null,
                null,
                null,
                0,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (entered)
            {
                _operationGate.Release();
            }
        }

        // A release changes no layout, but the frame no longer describes the desktop truthfully.
        ForgetFrame();
    }

    private void ForgetFrame()
    {
        _latestFrame = null;
        _delivered = null;
    }

    /// <summary>
    /// Drift-checks an element id against the snapshot, then refuses send/delete/pay/password
    /// actions until the call carries <c>confirmRisk</c>. Neither check moves the pointer.
    /// </summary>
    private async Task GuardBeforeActionAsync(
        ComputerUseInteractRequest request,
        FrameState frame,
        CancellationToken cancellationToken)
    {
        string? label = null;
        if (!string.IsNullOrWhiteSpace(request.ElementId)
            && frame.Elements is { } elements
            && elements.TryGetValue(request.ElementId, out var expected))
        {
            label = expected.Name;
            var token = frame.UiToken;
            var elementId = request.ElementId;
            var live = await RunBoundedUiAutomationAsync(
                () => uiBackend.TryDescribeElement(token, elementId, out var identity)
                    ? identity
                    : (ComputerUseElementIdentity?)null,
                cancellationToken).ConfigureAwait(false);
            var why = ComputerUseElementDrift.Changed(expected, live);
            if (why is not null)
            {
                throw new ComputerUseException(
                    ComputerUseErrorCodes.StaleTarget,
                    $"Element '{elementId}' changed before the action ({why}).",
                    "Call getState and use the new element id. Do not retry this id.");
            }
        }

        var risk = ComputerUseActionRisk.Classify(request.Action, label, request.Key);
        if (risk != ComputerUseRiskClass.None && !request.ConfirmRisk)
        {
            throw new ComputerUseException(
                ComputerUseErrorCodes.ConfirmationRequired,
                $"Refused to {request.Action}: it looks like a {ComputerUseActionRisk.ToWireValue(risk)} action.",
                "Call the same method again with confirmRisk:true so the user gets an approval card. "
                + "Do not set confirmRisk until this refusal, and do not claim the action ran.");
        }
    }

    /// <summary>
    /// Flashes where the action is about to land, then waits the configured lead time so the user can
    /// see it before the input is injected.
    ///
    /// The hint is best-effort: an indicator that fails to draw must never fail the action, so every
    /// failure here is swallowed. The lead delay is still honoured so the animation is not a
    /// sub-frame flash.
    /// </summary>
    private async Task ShowActivityHintAsync(
        ComputerUseInteractRequest request,
        FrameState frame,
        bool hasElementId,
        int x,
        int y,
        CancellationToken cancellationToken)
    {
        if (activityHighlighter is not { IsEnabled: true })
        {
            return;
        }

        try
        {
            var outlined = false;
            if (hasElementId && !string.IsNullOrWhiteSpace(request.ElementId))
            {
                var token = frame.UiToken;
                var elementId = request.ElementId!;
                var bounds = await RunBoundedUiAutomationAsync(
                    () => uiBackend.TryGetElementBounds(
                        token,
                        elementId,
                        out var bx,
                        out var by,
                        out var bw,
                        out var bh)
                            ? new ElementOutline(bx, by, bw, bh)
                            : null,
                    cancellationToken).ConfigureAwait(false);

                if (bounds is { Width: > 0, Height: > 0 })
                {
                    // Bounds come from the backend so the outline matches the live element rather
                    // than the coordinates resolved a moment earlier.
                    activityHighlighter.HighlightRect(
                        bounds.X,
                        bounds.Y,
                        bounds.Width,
                        bounds.Height,
                        request.Action);
                    outlined = true;
                }
            }

            if (!outlined)
            {
                activityHighlighter.HighlightPoint(x, y, request.Action);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Draw failures are cosmetic; never let them block the action.
        }

        var lead = _settings.ActivityIndicatorLeadMs;
        if (lead > 0)
        {
            await Task.Delay(lead, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs the element-native channel when the arguments select it. Returns false when the action
    /// has no native form, no element was supplied, pixel coordinates were given, or the control
    /// exposes no usable pattern — in every one of those cases the caller falls back to coordinate
    /// input so no functionality is lost.
    /// </summary>
    private async Task<bool> TryRunElementNativeAsync(
        ComputerUseInteractRequest request,
        string uiToken,
        bool hasElementId,
        bool hasImagePoint,
        bool hasPhysicalPoint,
        bool isPointerAction,
        CancellationToken cancellationToken)
    {
        if (!hasElementId || hasImagePoint)
        {
            return false;
        }

        // Only the pure "element_id and nothing else" shape activates the native channel. Pixels
        // still win, and explicit physical coordinates mean the caller wants real pointer input.
        if (ComputerUseResolveStrategyClassifier.Resolve(
                request.Action,
                hasElementId,
                hasImagePoint,
                hasPhysicalPoint) != ComputerUseResolveStrategy.ElementNative)
        {
            return false;
        }

        if (isPointerAction && !ComputerUseResolveStrategyClassifier.HasElementNativeForm(request.Action))
        {
            return false;
        }

        var outcome = await RunBoundedUiAutomationAsync(
            () => uiBackend.TryExecuteElementAction(
                uiToken,
                request.ElementId!,
                request.Action,
                request.Key,
                request.ScrollDelta,
                request.Text),
            cancellationToken).ConfigureAwait(false);
        return outcome.Applied;
    }

    /// <summary>
    /// Names the window a freshness failure is about: the process when the backend could read one,
    /// the handle otherwise. A bare "the foreground window changed" told the model nothing it could
    /// act on, so it retried the same click instead of re-observing.
    /// </summary>
    private static string DescribeWindow(string? processName, nint handle)
    {
        var id = $"0x{(long)handle:X}";
        return string.IsNullOrWhiteSpace(processName) ? id : $"{processName} ({id})";
    }

    private static void EnsureImagePointInFrame(
        int imageX,
        int imageY,
        int imageWidth,
        int imageHeight,
        string parameterName)
    {
        if (ComputerUseCoordinateMapper.IsImagePointInFrame(imageX, imageY, imageWidth, imageHeight))
        {
            return;
        }

        throw new ComputerUseException(
            "invalid_args",
            $"{parameterName} must be screenshot pixels in [0,{imageWidth}) x [0,{imageHeight}). "
            + "Do not pass UI tree bounds (physical) or dpi-scaled values as image coordinates.");
    }
}
