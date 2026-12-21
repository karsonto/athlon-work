using System.Text.Json;

namespace Athlon.Agent.CuaProtocol;

/// <summary>Envelope discriminators carried in the <c>kind</c> field of every line.</summary>
public static class CuaHelperKinds
{
    public const string Call = "call";
    public const string Result = "result";
    public const string Error = "error";
    public const string Event = "event";
    public const string Ack = "ack";
}

/// <summary>Event names the helper raises towards the host.</summary>
public static class CuaHelperEvents
{
    /// <summary>First line of the stream: the helper is alive and reports its protocol version.</summary>
    public const string Ready = "helper/ready";

    /// <summary>Every native request, emitted once before the helper validates it.</summary>
    public const string OperationSubmit = "cua/operation-submit";

    /// <summary>
    /// The helper finished every check that can refuse the operation and is about to act. Pointer
    /// input waits for the host to acknowledge; every other input proceeds immediately.
    /// </summary>
    public const string OperationPrepare = "cua/operation-prepare";
}

/// <summary>Methods the host can invoke on the helper.</summary>
public static class CuaHelperMethods
{
    public const string Ping = "ping";
    public const string GetCapabilities = "getCapabilities";
    public const string ListWindows = "listWindows";
    public const string ActivateWindow = "activateWindow";

    /// <summary>Raises a window over its peers without taking the foreground.</summary>
    public const string ShowNoActivate = "showNoActivate";

    /// <summary>Posts a click to a window's message queue, leaving the foreground alone.</summary>
    public const string PostClick = "postClick";

    /// <summary>Posts characters to a window's message queue, leaving the foreground alone.</summary>
    public const string PostText = "postText";

    /// <summary>Posts a key or hotkey (for example <c>CTRL+S</c>) to a window, leaving the foreground alone.</summary>
    public const string PostKey = "postKey";

    /// <summary>
    /// Captures one window's own pixels — occluded, unfocused and never raised — so the preview and
    /// the model both see the application being operated instead of whatever window happens to be on
    /// top of it.
    /// </summary>
    public const string CaptureWindow = "captureWindow";

    /// <summary>Walks the requested (or foreground) window and returns the accessibility tree.</summary>
    public const string CaptureUiTree = "captureUiTree";

    /// <summary>Resolves the clickable point of one element from a previous capture.</summary>
    public const string ElementClickablePoint = "elementClickablePoint";

    /// <summary>Drives an element through its own UI Automation pattern, without moving the pointer.</summary>
    public const string ElementAction = "elementAction";

    /// <summary>Reports whether an element from a previous capture still exists.</summary>
    public const string ElementAvailable = "elementAvailable";

    /// <summary>Physical desktop bounds of one element, used to outline it before acting.</summary>
    public const string ElementBounds = "elementBounds";

    /// <summary>Live role, accessible name and bounds. The name is not the control value.</summary>
    public const string ElementIdentity = "elementIdentity";

    /// <summary>Name/element lookup used by the wait conditions.</summary>
    public const string MatchesCurrentDesktop = "matchesCurrentDesktop";

    /// <summary>Foreground window handle, title and process name.</summary>
    public const string ForegroundWindowIdentity = "foregroundWindowIdentity";

    /// <summary>Pointer and keyboard injection. Pointer actions pass through the prepare gate.</summary>
    public const string InjectInput = "injectInput";

    /// <summary>
    /// Cancels in-flight inject/drag delays and releases any held mouse button or key.
    /// Dispatched off the read loop so Stop can interrupt a running inject without waiting for it.
    /// </summary>
    public const string Abort = "abort";

    /// <summary>
    /// Demonstrates the prepare-gate: the helper announces a pointer operation, waits for the host's
    /// acknowledgement, then reports what happened. Replaced by real pointer input in the native phase.
    /// </summary>
    public const string PointerProbe = "pointerProbe";
}

/// <summary>A parsed inbound line.</summary>
/// <param name="Kind">One of <see cref="CuaHelperKinds"/>.</param>
/// <param name="Id">Call id, for <c>call</c>.</param>
/// <param name="Method">Method name, for <c>call</c>.</param>
/// <param name="OperationId">Operation id, for <c>ack</c>.</param>
/// <param name="Params">Cloned parameters so the caller owns no document lifetime.</param>
/// <param name="Result">Cloned result payload, for <c>result</c>.</param>
/// <param name="Code">Error code, for <c>error</c>.</param>
/// <param name="Message">Error message, for <c>error</c>.</param>
public sealed record CuaHelperInbound(
    string Kind,
    string? Id,
    string? Method,
    string? OperationId,
    JsonElement Params,
    JsonElement Result,
    string? Code,
    string? Message);

/// <summary>
/// Newline-delimited JSON framing for the helper channel.
///
/// One compact JSON object per line in both directions, so a request, the events it raises and the
/// host's acknowledgement share a single ordered stream. Events carry <c>waitsForAck</c>: the helper
/// blocks pointer input until the matching <c>ack</c> arrives, which is what lets the host animate or
/// veto a click before it lands.
/// </summary>
public static class CuaHelperProtocol
{
    /// <summary>
    /// Payloads are handed to the model verbatim and parsed by the host, so both ends must agree on
    /// one casing.
    ///
    /// Records such as <c>WindowsDesktop.WindowInfo</c> used to cross the wire as
    /// <c>Hwnd</c>/<c>Title</c>/<c>ProcessName</c> while the host read <c>hwnd</c>/<c>title</c>. Every
    /// window was therefore dropped on arrival, the session's handle table stayed empty, and
    /// <c>getApp</c>/<c>findApps</c> answered "no visible window matches" for windows <c>listWindows</c>
    /// had just reported.
    /// </summary>
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Call(string id, string method, object? parameters = null) =>
        JsonSerializer.Serialize(new
        {
            kind = CuaHelperKinds.Call,
            id,
            method,
            @params = parameters
        }, SerializerOptions);

    public static string Ack(string operationId) =>
        JsonSerializer.Serialize(new
        {
            kind = CuaHelperKinds.Ack,
            operationId
        }, SerializerOptions);

    public static string Result(string id, object? result) =>
        JsonSerializer.Serialize(new
        {
            kind = CuaHelperKinds.Result,
            id,
            result
        }, SerializerOptions);

    public static string Error(string id, string code, string message) =>
        JsonSerializer.Serialize(new
        {
            kind = CuaHelperKinds.Error,
            id,
            code,
            message
        }, SerializerOptions);

    public static string Event(string eventName, string? operationId, bool waitsForAck, object? payload) =>
        JsonSerializer.Serialize(new
        {
            kind = CuaHelperKinds.Event,
            @event = eventName,
            operationId,
            waitsForAck,
            payload
        }, SerializerOptions);

    /// <summary>Parses one line. Blank input and malformed JSON return false rather than throwing.</summary>
    public static bool TryParse(string? line, out CuaHelperInbound inbound)
    {
        inbound = default!;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            inbound = new CuaHelperInbound(
                kindElement.GetString() ?? string.Empty,
                ReadString(root, "id"),
                ReadString(root, "method"),
                ReadString(root, "operationId"),
                root.TryGetProperty("params", out var parameters) ? parameters.Clone() : default,
                root.TryGetProperty("result", out var result) ? result.Clone() : default,
                ReadString(root, "code"),
                ReadString(root, "message"));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
