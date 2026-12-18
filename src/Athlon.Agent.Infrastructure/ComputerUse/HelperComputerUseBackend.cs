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
            (nint)GetLong(root, "foregroundWindowHandle"));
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
}
