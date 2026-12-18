using System.Collections.Concurrent;
using System.Text.Json;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.CuaProtocol;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// Host end of the helper channel: correlates call results, raises the helper's operation events and
/// answers the prepare gate. Split from the process wrapper so the framing and the pointer gate are
/// testable without spawning a helper.
///
/// A refused prepare is answered by <em>not</em> acknowledging: the helper's bounded wait expires and
/// it reports the operation as unacknowledged, so the pointer input never lands.
/// </summary>
public sealed class CuaHelperChannel(TextWriter writer, ICuaHelperObserver? observer = null)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CuaHelperOutcome>> _pending =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ICuaHelperObserver _observer = observer ?? NullCuaHelperObserver.Instance;
    private int _nextId;

    /// <summary>Sends a call and waits for the helper's result or error.</summary>
    public async Task<CuaHelperOutcome> CallAsync(
        string method,
        object? parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var id = $"call-{Interlocked.Increment(ref _nextId)}";
        var completion = new TaskCompletionSource<CuaHelperOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await WriteAsync(CuaHelperProtocol.Call(id, method, parameters), cancellationToken).ConfigureAwait(false);

            var finished = await Task.WhenAny(completion.Task, Task.Delay(timeout, cancellationToken))
                .ConfigureAwait(false);
            if (finished != completion.Task)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CuaHelperOutcome.Timeout(method);
            }

            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Consumes one line from the helper. Malformed input is ignored.</summary>
    public async Task HandleLineAsync(string? line, CancellationToken cancellationToken = default)
    {
        if (!CuaHelperProtocol.TryParse(line, out var inbound))
        {
            return;
        }

        switch (inbound.Kind)
        {
            case CuaHelperKinds.Result:
                if (inbound.Id is { } resultId && _pending.TryGetValue(resultId, out var resultTarget))
                {
                    resultTarget.TrySetResult(CuaHelperOutcome.FromResult(inbound.Result));
                }

                break;

            case CuaHelperKinds.Error:
                if (inbound.Id is { } errorId && _pending.TryGetValue(errorId, out var errorTarget))
                {
                    errorTarget.TrySetResult(CuaHelperOutcome.FromError((
                        inbound.Code ?? "helper.failed",
                        inbound.Message ?? "The computer-use helper reported an error.")));
                }

                break;

            case CuaHelperKinds.Event:
                await HandleEventAsync(line!, inbound, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleEventAsync(string line, CuaHelperInbound inbound, CancellationToken cancellationToken)
    {
        // Error and result lines carry their own fields; events keep the payload under `payload`.
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        var eventName = GetString(root, "event");
        var operationId = GetString(root, "operationId") ?? string.Empty;
        var payload = root.TryGetProperty("payload", out var payloadElement)
            ? payloadElement.Clone()
            : default;
        var payloadJson = payload.ValueKind == JsonValueKind.Undefined ? "{}" : payload.GetRawText();
        var inputKind = payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("input", out var input)
                ? input.ValueKind == JsonValueKind.String ? input.GetString() ?? string.Empty : "pointer"
                : string.Empty;

        switch (eventName)
        {
            case CuaHelperEvents.OperationSubmit:
                _observer.OnSubmitted(new CuaHelperOperation(
                    operationId,
                    GetString(root, "method") ?? inbound.Method ?? string.Empty,
                    inputKind,
                    payloadJson));
                break;

            case CuaHelperEvents.OperationPrepare:
                var operation = new CuaHelperOperation(
                    operationId,
                    GetString(root, "method") ?? inbound.Method ?? string.Empty,
                    inputKind,
                    payloadJson);
                var waitsForAck = root.TryGetProperty("waitsForAck", out var waits)
                    && waits.ValueKind == JsonValueKind.True;
                if (!waitsForAck)
                {
                    _observer.OnSubmitted(operation);
                    break;
                }

                if (await _observer.OnPreparingAsync(operation, cancellationToken).ConfigureAwait(false))
                {
                    await WriteAsync(CuaHelperProtocol.Ack(operationId), cancellationToken).ConfigureAwait(false);
                }

                break;
        }
    }

    private async Task WriteAsync(string line, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Result of one helper call.</summary>
public sealed record CuaHelperOutcome(bool Success, string? ErrorCode, string? ErrorMessage, string PayloadJson)
{
    public static CuaHelperOutcome FromResult(JsonElement result) =>
        new(true, null, null, result.ValueKind == JsonValueKind.Undefined ? "{}" : result.GetRawText());

    public static CuaHelperOutcome FromError((string Code, string Message) error) =>
        new(false, error.Code, error.Message, "{}");

    public static CuaHelperOutcome Timeout(string method) =>
        new(false, "helper.timeout", $"`{method}` did not answer within the helper timeout.", "{}");
}
