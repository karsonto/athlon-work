using System.Text;
using System.Text.Json;
using Athlon.Agent.CuaProtocol;
using Athlon.Agent.CuaHelper;

// Out-of-process computer-use helper.
//
// The host keeps the WPF process responsive and owns approval/consent; this process owns UI
// Automation and Win32 input. Everything travels as one compact JSON object per line over stdio,
// so calls, the events they raise and the host's acknowledgements share a single ordered stream.

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);

var writeGate = new object();
var ackGate = new object();
var pendingAcks = new Dictionary<string, TaskCompletionSource<bool>>(StringComparer.Ordinal);
var operationSequence = 0;
var shutdown = false;
var uiAutomation = new UiAutomationTree();
// Shared by inject / drag so Abort can interrupt delays without waiting for the call to finish.
var inputAbortGate = new object();
var inputAbort = new CancellationTokenSource();

// Calls run detached from the read loop, so their handles are tracked here to drain on exit.
var inFlightGate = new object();
var inFlight = new List<Task>();

CancellationToken CurrentInputAbortToken()
{
    lock (inputAbortGate)
    {
        return inputAbort.Token;
    }
}

void AbortInput()
{
    CancellationTokenSource previous;
    lock (inputAbortGate)
    {
        previous = inputAbort;
        inputAbort = new CancellationTokenSource();
    }

    try
    {
        previous.Cancel();
    }
    catch (ObjectDisposedException)
    {
    }

    try
    {
        previous.Dispose();
    }
    catch (ObjectDisposedException)
    {
    }

    NativeInput.ReleaseHeldInputs();
}

void Send(string line)
{
    lock (writeGate)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}

string NextOperationId() => $"op-{Interlocked.Increment(ref operationSequence)}";

Send(CuaHelperProtocol.Event(
    CuaHelperEvents.Ready,
    operationId: null,
    waitsForAck: false,
    payload: new { protocol = 1, pid = Environment.ProcessId }));

while (!shutdown && Console.In.ReadLine() is { } line)
{
    if (!CuaHelperProtocol.TryParse(line, out var inbound))
    {
        continue;
    }

    if (inbound.Kind == CuaHelperKinds.Ack)
    {
        if (inbound.OperationId is { } ackedId)
        {
            TaskCompletionSource<bool>? completion;
            lock (ackGate)
            {
                pendingAcks.Remove(ackedId, out completion);
            }

            completion?.TrySetResult(true);
        }

        continue;
    }

    if (inbound.Kind != CuaHelperKinds.Call || inbound.Id is not { } callId)
    {
        continue;
    }

    // Dispatch off the read loop. Prepare-gated methods wait for the host's ack, and that ack is
    // another line on this same stdin stream — awaiting them here would deadlock the only reader
    // and every pointer action would time out after the full ack wait.
    lock (inFlightGate)
    {
        inFlight.Add(Task.Run(() => HandleCallAsync(inbound, callId)));
    }
}

Task[] drain;
lock (inFlightGate)
{
    drain = inFlight.ToArray();
}

await Task.WhenAll(drain).ConfigureAwait(false);

async Task HandleCallAsync(CuaHelperInbound inbound, string callId)
{
    try
    {
        switch (inbound.Method)
        {
            case CuaHelperMethods.Ping:
                Send(CuaHelperProtocol.Result(callId, new { pong = true }));
                break;

            case CuaHelperMethods.GetCapabilities:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    appLevelAccessibility = false,
                    windowLevelAccessibility = true,
                    keyboard = new[] { "window" },
                    systemInput = false,
                    pointerGate = true,
                    processIsolation = true
                }));
                break;

            case CuaHelperMethods.ListWindows:
                var foregroundOnly = inbound.Params.ValueKind == JsonValueKind.Object
                    && inbound.Params.TryGetProperty("foregroundOnly", out var foregroundFlag)
                    && foregroundFlag.ValueKind == JsonValueKind.True;
                var includeMinimized = inbound.Params.ValueKind == JsonValueKind.Object
                    && inbound.Params.TryGetProperty("includeMinimized", out var minimizedFlag)
                    && minimizedFlag.ValueKind == JsonValueKind.True;
                Send(CuaHelperProtocol.Result(callId, new
                {
                    windows = WindowsDesktop.ListWindows(foregroundOnly, includeMinimized)
                }));
                break;

            case CuaHelperMethods.ActivateWindow:
                var hwnd = inbound.Params.ValueKind == JsonValueKind.Object
                    && inbound.Params.TryGetProperty("hwnd", out var hwndElement)
                    && hwndElement.TryGetInt64(out var parsedHwnd)
                        ? parsedHwnd
                        : 0;
                // Report the foreground window that actually won, not the one we asked for. The host
                // turns this into a failure when Windows refused, so the model stops acting on a
                // window that is still behind.
                Send(CuaHelperProtocol.Result(callId, WindowsDesktop.ActivateWindow(hwnd)));
                break;

            case CuaHelperMethods.ShowNoActivate:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    shown = WindowsDesktop.ShowNoActivate(ReadLong(inbound, "hwnd") ?? 0)
                }));
                break;

            case CuaHelperMethods.PostClick:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    clicked = WindowsDesktop.PostClick(
                        ReadLong(inbound, "hwnd") ?? 0,
                        ReadInt(inbound, "screenX") ?? 0,
                        ReadInt(inbound, "screenY") ?? 0,
                        string.Equals(ReadString(inbound, "button"), "right", StringComparison.OrdinalIgnoreCase))
                }));
                break;

            case CuaHelperMethods.PostText:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    typed = WindowsDesktop.PostText(
                        ReadLong(inbound, "hwnd") ?? 0,
                        ReadString(inbound, "text") ?? string.Empty)
                }));
                break;

            case CuaHelperMethods.PostKey:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    pressed = WindowsDesktop.PostKey(
                        ReadLong(inbound, "hwnd") ?? 0,
                        ReadString(inbound, "key") ?? string.Empty)
                }));
                break;

            case CuaHelperMethods.CaptureWindow:
                // Window pixels, not a desktop rectangle: the picture the preview and the model get
                // is the operated application even when another window covers it, and nothing is
                // raised or focused to produce it.
                var capturedWindow = WindowCapture.Capture(
                    ReadLong(inbound, "hwnd") ?? 0,
                    ReadInt(inbound, "timeoutMs") ?? 2000);
                Send(CuaHelperProtocol.Result(callId, new
                {
                    mimeType = capturedWindow.MimeType,
                    data = Convert.ToBase64String(capturedWindow.ImageBytes),
                    pixelWidth = capturedWindow.PixelWidth,
                    pixelHeight = capturedWindow.PixelHeight,
                    left = capturedWindow.Left,
                    top = capturedWindow.Top,
                    width = capturedWindow.Width,
                    height = capturedWindow.Height,
                    via = capturedWindow.Via
                }));
                break;

            case CuaHelperMethods.CaptureUiTree:
                var tree = uiAutomation.Capture(
                    ReadInt(inbound, "maxDepth") ?? 3,
                    ReadInt(inbound, "maxNodes") ?? 40,
                    ReadInt(inbound, "monitorLeft"),
                    ReadInt(inbound, "monitorTop"),
                    ReadInt(inbound, "monitorWidth"),
                    ReadInt(inbound, "monitorHeight"),
                    ReadInt(inbound, "imageWidth"),
                    ReadInt(inbound, "imageHeight"),
                    ReadLong(inbound, "rootHandle") ?? 0);
                Send(CuaHelperProtocol.Result(callId, new
                {
                    token = tree.Token,
                    json = tree.Json,
                    elementIds = tree.ElementIds,
                    foregroundWindowTitle = tree.ForegroundWindowTitle,
                    foregroundProcessName = tree.ForegroundProcessName,
                    foregroundWindowHandle = tree.ForegroundWindowHandle,
                    partial = tree.Partial
                }));
                break;

            case CuaHelperMethods.ElementClickablePoint:
                var pointToken = ReadString(inbound, "token") ?? string.Empty;
                var pointElementId = ReadString(inbound, "elementId") ?? string.Empty;
                var hasPoint = uiAutomation.TryGetClickablePoint(pointToken, pointElementId, out var px, out var py);
                Send(CuaHelperProtocol.Result(callId, new { found = hasPoint, x = px, y = py }));
                break;

            case CuaHelperMethods.ElementAction:
                var actionOutcome = uiAutomation.TryExecuteElementAction(
                    ReadString(inbound, "token") ?? string.Empty,
                    ReadString(inbound, "elementId") ?? string.Empty,
                    ReadString(inbound, "elementAction") ?? string.Empty,
                    ReadString(inbound, "key"),
                    ReadInt(inbound, "scrollDelta") ?? 0,
                    ReadString(inbound, "text"));
                Send(CuaHelperProtocol.Result(callId, new
                {
                    applied = actionOutcome.Applied,
                    errorCode = actionOutcome.ErrorCode,
                    detail = actionOutcome.Detail
                }));
                break;

            case CuaHelperMethods.ElementAvailable:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    available = uiAutomation.IsElementAvailable(
                        ReadString(inbound, "token") ?? string.Empty,
                        ReadString(inbound, "elementId") ?? string.Empty)
                }));
                break;

            case CuaHelperMethods.MatchesCurrentDesktop:
                Send(CuaHelperProtocol.Result(callId, new
                {
                    matched = uiAutomation.MatchesCurrentDesktop(
                        ReadString(inbound, "token"),
                        ReadString(inbound, "elementId"),
                        ReadString(inbound, "name"))
                }));
                break;

            case CuaHelperMethods.ElementIdentity:
                var described = uiAutomation.TryDescribeElement(
                    ReadString(inbound, "token") ?? string.Empty,
                    ReadString(inbound, "elementId") ?? string.Empty,
                    out var describedIdentity);
                Send(CuaHelperProtocol.Result(callId, new
                {
                    found = described,
                    role = describedIdentity.Role,
                    name = describedIdentity.Name,
                    x = describedIdentity.X,
                    y = describedIdentity.Y,
                    width = describedIdentity.Width,
                    height = describedIdentity.Height,
                    hasBounds = describedIdentity.HasBounds
                }));
                break;

            case CuaHelperMethods.ElementBounds:
                var hasBounds = uiAutomation.TryGetElementBounds(
                    ReadString(inbound, "token") ?? string.Empty,
                    ReadString(inbound, "elementId") ?? string.Empty,
                    out var boundsX,
                    out var boundsY,
                    out var boundsWidth,
                    out var boundsHeight);
                Send(CuaHelperProtocol.Result(callId, new
                {
                    found = hasBounds,
                    x = boundsX,
                    y = boundsY,
                    width = boundsWidth,
                    height = boundsHeight
                }));
                break;

            case CuaHelperMethods.ForegroundWindowIdentity:
                var identity = uiAutomation.GetForegroundWindowIdentity();
                Send(CuaHelperProtocol.Result(callId, new
                {
                    handle = identity.Handle,
                    title = identity.Title,
                    processName = identity.ProcessName
                }));
                break;

            case CuaHelperMethods.InjectInput:
                await InjectInputAsync(inbound).ConfigureAwait(false);
                Send(CuaHelperProtocol.Result(callId, new { executed = true }));
                break;

            case CuaHelperMethods.Abort:
                AbortInput();
                // Also unblock any prepare-gate waits so a Stop mid-ack does not sit for 5s.
                TaskCompletionSource<bool>[] waiting;
                lock (ackGate)
                {
                    waiting = pendingAcks.Values.ToArray();
                    pendingAcks.Clear();
                }

                foreach (var completion in waiting)
                {
                    completion.TrySetResult(false);
                }

                Send(CuaHelperProtocol.Result(callId, new { aborted = true }));
                break;

            case CuaHelperMethods.PointerProbe:
                Send(CuaHelperProtocol.Result(callId, await ProbePointerAsync(inbound).ConfigureAwait(false)));
                break;

            default:
                Send(CuaHelperProtocol.Error(
                    callId,
                    "helper.unknown_method",
                    $"`{inbound.Method}` is not handled by this helper."));
                break;
        }
    }
    catch (OperationCanceledException)
    {
        Send(CuaHelperProtocol.Error(callId, "helper.aborted", "Computer Use input was aborted."));
    }
    catch (Exception ex)
    {
        Send(CuaHelperProtocol.Error(callId, "helper.failed", ex.Message));
    }
}

async Task<object> ProbePointerAsync(CuaHelperInbound inbound)
{
    var operationId = NextOperationId();

    // Submit is fire-and-forget: the host may observe it, but it never gates the operation.
    Send(CuaHelperProtocol.Event(
        CuaHelperEvents.OperationSubmit,
        operationId,
        waitsForAck: false,
        payload: new { method = inbound.Method, input = "pointer" }));

    var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    lock (ackGate)
    {
        pendingAcks[operationId] = completion;
    }

    // Prepare waits: pointer input only lands after the host acknowledges, which is where a host
    // draws the click indicator or refuses the operation.
    Send(CuaHelperProtocol.Event(
        CuaHelperEvents.OperationPrepare,
        operationId,
        waitsForAck: true,
        payload: new { method = inbound.Method, input = new { kind = "pointer" } }));

    var acknowledged = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)))
        .ConfigureAwait(false) == completion.Task;

    lock (ackGate)
    {
        pendingAcks.Remove(operationId);
    }

    return new { operationId, acknowledged };
}

static int? ReadInt(CuaHelperInbound inbound, string name) =>
    inbound.Params.ValueKind == JsonValueKind.Object
    && inbound.Params.TryGetProperty(name, out var value)
    && value.ValueKind == JsonValueKind.Number
    && value.TryGetInt32(out var parsed)
        ? parsed
        : null;

static long? ReadLong(CuaHelperInbound inbound, string name) =>
    inbound.Params.ValueKind == JsonValueKind.Object
    && inbound.Params.TryGetProperty(name, out var value)
    && value.ValueKind == JsonValueKind.Number
    && value.TryGetInt64(out var parsed)
        ? parsed
        : null;

static string? ReadString(CuaHelperInbound inbound, string name) =>
    inbound.Params.ValueKind == JsonValueKind.Object
    && inbound.Params.TryGetProperty(name, out var value)
    && value.ValueKind == JsonValueKind.String
        ? value.GetString()
        : null;

async Task InjectInputAsync(CuaHelperInbound inbound)
{
    var action = ReadString(inbound, "action") ?? string.Empty;

    // Pointer input only lands after the host acknowledges, which is where it draws the click
    // indicator or refuses the action outright. Keyboard input does not move the pointer, so it
    // proceeds immediately.
    if (NativeInput.IsPointerAction(action))
    {
        var operationId = NextOperationId();
        Send(CuaHelperProtocol.Event(
            CuaHelperEvents.OperationSubmit,
            operationId,
            waitsForAck: false,
            payload: new { method = inbound.Method, input = "pointer", action }));

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (ackGate)
        {
            pendingAcks[operationId] = completion;
        }

        Send(CuaHelperProtocol.Event(
            CuaHelperEvents.OperationPrepare,
            operationId,
            waitsForAck: true,
            payload: new
            {
                method = inbound.Method,
                action,
                input = new { kind = "pointer", x = ReadInt(inbound, "x"), y = ReadInt(inbound, "y") }
            }));

        var acknowledged = await Task.WhenAny(
                completion.Task,
                Task.Delay(TimeSpan.FromSeconds(5), CurrentInputAbortToken()))
            .ConfigureAwait(false) == completion.Task;

        lock (ackGate)
        {
            pendingAcks.Remove(operationId);
        }

        if (!acknowledged)
        {
            // A refused prepare must not move the pointer.
            CurrentInputAbortToken().ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "The host did not acknowledge the pointer operation; input was not injected.");
        }
    }

    await NativeInput.ExecuteAsync(
        action,
        ReadInt(inbound, "x") ?? 0,
        ReadInt(inbound, "y") ?? 0,
        ReadInt(inbound, "endX"),
        ReadInt(inbound, "endY"),
        ReadString(inbound, "text"),
        ReadString(inbound, "key"),
        ReadInt(inbound, "scrollDelta") ?? 0,
        ReadInt(inbound, "doubleClickIntervalMs") ?? 80,
        ReadInt(inbound, "dragArmDelayMs") ?? 120,
        ReadInt(inbound, "dragSteps") ?? 16,
        ReadInt(inbound, "dragStepDelayMs") ?? 16,
        ReadInt(inbound, "dragHoldDelayMs") ?? 80,
        CurrentInputAbortToken()).ConfigureAwait(false);
}
