using System.Text.Json;
using System.Text.Json.Serialization;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Generic bidirectional RPC + state-patch + host-event bridge shared across the React WebView shell.
/// Requests flow page -> host as <c>{ type: "rpcRequest", id, method, params }</c> and return as
/// <c>{ command: "rpcResponse", id, ok, result?, error? }</c>.
/// State snapshots flow host -> page as <c>{ command: "statePatch", topic, version, state }</c>.
/// Method name constants: <see cref="WebBridgeMethods"/> (keep in sync with
/// <c>web/athlon-chat/src/protocol/methods.ts</c>). Architecture: <c>docs/architecture.md</c>.
/// </summary>
public sealed class WebBridgeDispatcher
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Dictionary<string, Func<JsonElement?, IReadOnlyList<object>?, Task<object?>>> _handlers =
        new(StringComparer.Ordinal);

    public void Register(string method, Func<JsonElement?, IReadOnlyList<object>?, Task<object?>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[method] = handler;
    }

    public void Register(string method, Func<JsonElement?, Task<object?>> handler) =>
        Register(method, (parameters, _) => handler(parameters));

    public void RegisterSync(string method, Func<JsonElement?, object?> handler) =>
        Register(method, (parameters, _) => Task.FromResult(handler(parameters)));

    public bool HasMethod(string method) => _handlers.ContainsKey(method);

    public async Task<string> DispatchAsync(
        string id,
        string method,
        JsonElement? parameters,
        IReadOnlyList<object>? additionalObjects = null)
    {
        if (!_handlers.TryGetValue(method, out var handler))
        {
            return SerializeRpcError(id, $"Unknown IPC method '{method}'.");
        }

        try
        {
            var result = await handler(parameters, additionalObjects).ConfigureAwait(true);
            return SerializeRpcSuccess(id, result);
        }
        catch (Exception ex)
        {
            return SerializeRpcError(id, ex.Message);
        }
    }

    public static string SerializeRpcSuccess(string id, object? result) =>
        JsonSerializer.Serialize(new
        {
            command = "rpcResponse",
            id,
            ok = true,
            result
        }, JsonOptions);

    public static string SerializeRpcError(string id, string error) =>
        JsonSerializer.Serialize(new
        {
            command = "rpcResponse",
            id,
            ok = false,
            error
        }, JsonOptions);

    public static string SerializeStatePatch(string topic, long version, object state) =>
        JsonSerializer.Serialize(new
        {
            command = "statePatch",
            topic,
            version,
            state
        }, JsonOptions);

    public static string SerializeHostEvent(string eventName, object? payload = null) =>
        JsonSerializer.Serialize(new
        {
            command = "hostEvent",
            @event = eventName,
            payload
        }, JsonOptions);
}
