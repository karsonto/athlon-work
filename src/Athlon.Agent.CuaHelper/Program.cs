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
                Send(CuaHelperProtocol.Result(callId, new
                {
                    windows = WindowsDesktop.ListWindows(foregroundOnly)
                }));
                break;

            case CuaHelperMethods.ActivateWindow:
                var hwnd = inbound.Params.ValueKind == JsonValueKind.Object
                    && inbound.Params.TryGetProperty("hwnd", out var hwndElement)
                    && hwndElement.TryGetInt64(out var parsedHwnd)
                        ? parsedHwnd
                        : 0;
                Send(CuaHelperProtocol.Result(callId, new { activated = WindowsDesktop.ActivateWindow(hwnd) }));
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
