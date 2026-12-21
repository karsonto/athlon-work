using System.Text.Json;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.CuaProtocol;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// <see cref="IComputerUseUiBackend"/> served by the helper process.
///
/// Every member is synchronous because the host already runs these calls inside
/// <c>RunBoundedUiAutomationAsync</c>, which owns the timeout and the concurrency limit. Blocking on
/// the helper there is deliberate: it keeps the host's calling shape identical to the in-process
/// backend, so switching implementations cannot change behaviour.
/// </summary>
public sealed class HelperComputerUseUiBackend(CuaHelperClient client, TimeSpan? timeout = null)
    : IComputerUseUiBackend
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    public ComputerUseUiCaptureResult Capture(ComputerUseUiCaptureRequest request)
    {
        var payload = Call(CuaHelperMethods.CaptureUiTree, new
        {
            maxDepth = request.MaxDepth,
            maxNodes = request.MaxNodes,
            monitorLeft = request.MonitorLeft,
            monitorTop = request.MonitorTop,
            monitorWidth = request.MonitorWidth,
            monitorHeight = request.MonitorHeight,
            imageWidth = request.ImageWidth,
            imageHeight = request.ImageHeight,
            rootHandle = request.RootHandle.ToInt64()
        });

        using var document = payload;
        var root = document.RootElement;
        return new ComputerUseUiCaptureResult(
            GetString(root, "token"),
            GetString(root, "json"),
            GetStringArray(root, "elementIds"),
            GetString(root, "foregroundWindowTitle"),
            GetString(root, "foregroundProcessName"),
            (nint)GetLong(root, "foregroundWindowHandle"),
            GetBool(root, "partial"));
    }

    public bool TryGetClickablePoint(string token, string elementId, out int x, out int y)
    {
        x = 0;
        y = 0;
        using var document = Call(CuaHelperMethods.ElementClickablePoint, new { token, elementId });
        var root = document.RootElement;
        if (!GetBool(root, "found"))
        {
            return false;
        }

        x = GetInt(root, "x");
        y = GetInt(root, "y");
        return true;
    }

    public ComputerUseElementActionResult TryExecuteElementAction(
        string token,
        string elementId,
        string action,
        string? key,
        int scrollDelta,
        string? text)
    {
        using var document = Call(CuaHelperMethods.ElementAction, new
        {
            token,
            elementId,
            elementAction = action,
            key,
            scrollDelta,
            text
        });

        var root = document.RootElement;
        var applied = GetBool(root, "applied");
        return new ComputerUseElementActionResult(
            applied,
            GetStringOrNull(root, "errorCode"),
            GetStringOrNull(root, "detail"));
    }

    public bool IsElementAvailable(string token, string elementId)
    {
        using var document = Call(CuaHelperMethods.ElementAvailable, new { token, elementId });
        return GetBool(document.RootElement, "available");
    }

    public bool TryGetElementBounds(
        string token,
        string elementId,
        out int x,
        out int y,
        out int width,
        out int height)
    {
        x = 0;
        y = 0;
        width = 0;
        height = 0;

        using var document = Call(CuaHelperMethods.ElementBounds, new { token, elementId });
        var root = document.RootElement;
        if (!GetBool(root, "found"))
        {
            return false;
        }

        x = GetInt(root, "x");
        y = GetInt(root, "y");
        width = GetInt(root, "width");
        height = GetInt(root, "height");
        return true;
    }

    public bool TryDescribeElement(string token, string elementId, out ComputerUseElementIdentity identity)
    {
        identity = default;
        using var document = Call(CuaHelperMethods.ElementIdentity, new { token, elementId });
        var root = document.RootElement;
        if (!GetBool(root, "found"))
        {
            return false;
        }

        identity = new ComputerUseElementIdentity(
            GetString(root, "role"),
            GetString(root, "name"),
            GetInt(root, "x"),
            GetInt(root, "y"),
            GetInt(root, "width"),
            GetInt(root, "height"),
            GetBool(root, "hasBounds"));
        return true;
    }

    public bool MatchesCurrentDesktop(string? token, string? elementId, string? name)
    {
        using var document = Call(CuaHelperMethods.MatchesCurrentDesktop, new { token, elementId, name });
        return GetBool(document.RootElement, "matched");
    }

    public ComputerUseForegroundWindowInfo GetForegroundWindowIdentity()
    {
        using var document = Call(CuaHelperMethods.ForegroundWindowIdentity, null);
        var root = document.RootElement;
        return new ComputerUseForegroundWindowInfo(
            (nint)GetLong(root, "handle"),
            GetString(root, "title"),
            GetString(root, "processName"));
    }

    /// <summary>
    /// Runs one helper call and parses its result payload. A helper failure becomes a
    /// <see cref="ComputerUseException"/> with the helper's own error code so the tool layer can
    /// surface it like any other Computer Use error.
    /// </summary>
    private JsonDocument Call(string method, object? parameters)
    {
        var outcome = client
            .CallAsync(method, parameters, _timeout, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        if (!outcome.Success)
        {
            throw new ComputerUseException(
                outcome.ErrorCode ?? "helper.failed",
                outcome.ErrorMessage ?? $"The computer-use helper did not run `{method}`.");
        }

        return JsonDocument.Parse(outcome.PayloadJson);
    }

    private static string GetString(JsonElement root, string name) =>
        GetStringOrNull(root, name) ?? string.Empty;

    private static string? GetStringOrNull(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;

    private static long GetLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt64(out var parsed) ? parsed : 0;

    private static IReadOnlyCollection<string> GetStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var ids = new List<string>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                ids.Add(item.GetString() ?? string.Empty);
            }
        }

        return ids;
    }
}

/// <summary>
/// <see cref="IComputerUseInputBackend"/> served by the helper process. Pointer actions travel
/// through the helper's prepare gate, so the host can still refuse or animate them.
/// </summary>
public sealed class HelperComputerUseInputBackend(CuaHelperClient client, ComputerUseSettings settings)
    : IComputerUseInputBackend
{
    public async Task ExecuteAsync(
        string action,
        int x,
        int y,
        int? endX,
        int? endY,
        string? text,
        string? key,
        int scrollDelta,
        CancellationToken cancellationToken)
    {
        var outcome = await client.CallAsync(
            CuaHelperMethods.InjectInput,
            new
            {
                action,
                x,
                y,
                endX,
                endY,
                text,
                key,
                scrollDelta,
                doubleClickIntervalMs = settings.DoubleClickIntervalMs,
                dragArmDelayMs = settings.DragArmDelayMs,
                dragSteps = settings.DragSteps,
                dragStepDelayMs = settings.DragStepDelayMs,
                dragHoldDelayMs = settings.DragHoldDelayMs
            },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (!outcome.Success)
        {
            throw new ComputerUseException(
                outcome.ErrorCode ?? "helper.failed",
                outcome.ErrorMessage ?? $"The computer-use helper did not run `{CuaHelperMethods.InjectInput}`.");
        }
    }

    /// <inheritdoc />
    public bool SupportsBackgroundInput => true;

    /// <inheritdoc />
    public void Abort()
    {
        // Fire-and-forget: Stop must not await the helper round-trip. The helper dispatches off its
        // read loop, so abort can interrupt an in-flight inject/drag that still holds delays.
        _ = AbortAsync();
    }

    private async Task AbortAsync()
    {
        try
        {
            await client
                .CallAsync(CuaHelperMethods.Abort, null, TimeSpan.FromSeconds(5), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort; host Abort already cancelled the turn token.
        }
    }

    /// <summary>
    /// Posts the action into the target window's queue instead of injecting it at the cursor.
    ///
    /// Mouse and character input both live here: a system (SendInput) click activates the window under
    /// the pointer, which is what made the operated application jump to the front mid-run. Posting
    /// delivers the same event without touching z-order or focus. Drag, scroll and held-button input
    /// stay on the system route, where they need a real pointer.
    /// </summary>
    public async Task<bool> TryExecuteBackgroundAsync(
        nint windowHandle,
        string action,
        int screenX,
        int screenY,
        string? text,
        string? key,
        CancellationToken cancellationToken)
    {
        if (windowHandle == 0)
        {
            return false;
        }

        var hwnd = (long)windowHandle;
        var (method, payload, field) = action switch
        {
            "click" => (CuaHelperMethods.PostClick, (object)new { hwnd, screenX, screenY, button = "left" }, "clicked"),
            "right_click" => (CuaHelperMethods.PostClick, new { hwnd, screenX, screenY, button = "right" }, "clicked"),
            "type_text" => (CuaHelperMethods.PostText, new { hwnd, text }, "typed"),
            "key" or "hotkey" => (CuaHelperMethods.PostKey, new { hwnd, key }, "pressed"),
            _ => (string.Empty, (object)new { }, string.Empty)
        };

        if (method.Length == 0)
        {
            return false;
        }

        if (action == "double_click")
        {
            // A double click is two posted pairs; the target's own double-click detection does the rest.
            return await PostAsync(CuaHelperMethods.PostClick, new { hwnd, screenX, screenY, button = "left" }, "clicked", cancellationToken).ConfigureAwait(false)
                && await PostAsync(CuaHelperMethods.PostClick, new { hwnd, screenX, screenY, button = "left" }, "clicked", cancellationToken).ConfigureAwait(false);
        }

        return await PostAsync(method, payload, field, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> PostAsync(
        string method,
        object payload,
        string resultField,
        CancellationToken cancellationToken)
    {
        var outcome = await client
            .CallAsync(method, payload, TimeSpan.FromSeconds(15), cancellationToken)
            .ConfigureAwait(false);
        if (!outcome.Success)
        {
            return false;
        }

        using var document = JsonDocument.Parse(outcome.PayloadJson);
        return document.RootElement.TryGetProperty(resultField, out var value)
            && value.ValueKind == JsonValueKind.True;
    }
}

/// <summary>
/// <see cref="IComputerUseWindowCapture"/> served by the helper process.
///
/// The helper renders the window itself (Windows Graphics Capture, falling back to PrintWindow), so a
/// covered or unfocused application still produces a correct picture and nothing has to be raised to
/// take one.
/// </summary>
public sealed class HelperComputerUseWindowCapture(CuaHelperClient client, TimeSpan? timeout = null)
    : IComputerUseWindowCapture
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    public bool IsAvailable => true;

    /// <summary>
    /// Why the last capture attempt failed, in the helper's own words.
    ///
    /// The interface only reports null on failure, and the caller used to answer that with one
    /// generic sentence. The helper already knows the real reason — minimized, no usable size, no
    /// frame arrived, PrintWindow refused — and throwing it away meant the model was told "could not
    /// render" and retried the same arguments forever. Keeping the reason here lets the observation
    /// turn a dead end into something the caller can act on.
    /// </summary>
    public string? LastFailureReason { get; private set; }

    public async Task<ComputerUseWindowCaptureResult?> CaptureAsync(
        nint windowHandle,
        CancellationToken cancellationToken = default)
    {
        LastFailureReason = null;
        if (windowHandle == 0)
        {
            LastFailureReason = "the window handle is zero";
            return null;
        }

        var outcome = await client
            .CallAsync(
                CuaHelperMethods.CaptureWindow,
                new { hwnd = (long)windowHandle },
                _timeout,
                cancellationToken)
            .ConfigureAwait(false);
        if (!outcome.Success || string.IsNullOrWhiteSpace(outcome.PayloadJson))
        {
            LastFailureReason = DescribeOutcomeFailure(outcome);
            return null;
        }

        using var document = JsonDocument.Parse(outcome.PayloadJson);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.String)
        {
            LastFailureReason = "the helper returned no image data";
            return null;
        }

        var data = dataElement.GetString();
        if (string.IsNullOrEmpty(data))
        {
            LastFailureReason = "the helper returned an empty image";
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            LastFailureReason = "the helper returned image data that is not valid base64";
            return null;
        }

        return new ComputerUseWindowCaptureResult(
            bytes,
            root.TryGetProperty("mimeType", out var mime) && mime.ValueKind == JsonValueKind.String
                ? mime.GetString() ?? "image/png"
                : "image/png",
            ReadInt(root, "pixelWidth"),
            ReadInt(root, "pixelHeight"),
            ReadInt(root, "left"),
            ReadInt(root, "top"),
            ReadInt(root, "width"),
            ReadInt(root, "height"));
    }

    private static string DescribeOutcomeFailure(CuaHelperOutcome outcome)
    {
        if (!string.IsNullOrWhiteSpace(outcome.ErrorMessage))
        {
            return string.IsNullOrWhiteSpace(outcome.ErrorCode)
                ? outcome.ErrorMessage!
                : $"{outcome.ErrorCode}: {outcome.ErrorMessage}";
        }

        if (outcome.ErrorCode is { Length: > 0 } code)
        {
            return code;
        }

        // A successful call with no payload means the helper answered with nothing to show.
        return string.IsNullOrWhiteSpace(outcome.PayloadJson)
            ? "the helper returned no result"
            : "the helper returned an unexpected payload";
    }

    private static int ReadInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;
}
