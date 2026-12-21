using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Tools;
using Athlon.Agent.CuaProtocol;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// dsh-aligned object facade. One tool carries every operation: the caller selects an application
/// with <c>getApp</c>, reads its accessibility tree with <c>getState</c>, then acts through the
/// returned snapshot. App/window/snapshot handles live in <see cref="CuaSessionHandles"/> so they
/// survive across calls the way dsh retains its <c>cua</c> objects.
/// </summary>
public sealed class CuaTool(
    IComputerUseAutomationHost host,
    AppSettings settings,
    CuaHandleStore handles,
    ICuaApplicationGrantStore grants,
    IAgentRunContextAccessor runContextAccessor,
    CuaHelperClient? helper = null) : IAgentTool, IComputerUseTool
{
    /// <summary>Methods accepted by the single <c>cua</c> tool.</summary>
    public static readonly string[] Methods =
    [
        "getCapabilities", "listApps", "findApps", "getApp",
        "listWindows", "getWindow",
        "getState", "screenshot",
        "invoke", "setValue", "performAction", "selectText",
        "click", "typeText", "pressKey", "scroll", "drag",
        "mouseDown", "mouseUp", "keyDown", "keyUp", "releaseInputs",
        "backgroundClick", "backgroundText",
        "show", "activate",
        "launchApp",
        "runCode"
    ];

    /// <summary>Methods that reach the desktop for one application and therefore need consent.</summary>
    private static readonly HashSet<string> DesktopMethods = new(StringComparer.Ordinal)
    {
        "getState", "screenshot", "invoke", "setValue", "performAction", "selectText",
        "click", "typeText", "pressKey", "scroll", "drag",
        "mouseDown", "mouseUp", "keyDown", "keyUp",
        "backgroundClick", "backgroundText",
        "show", "activate"
        // launchApp resolves its own target then checks grants — it is not in this set because
        // consent keys off appHandle/windowId, which do not exist until after the launch.
    };

    private ComputerUseSettings ComputerUse => settings.ComputerUse;

    public ToolDefinition Definition
    {
        get
        {
            // `useSystemInput` is declared only while system input is permitted. Hiding the parameter
            // is a stronger guarantee than rejecting it at call time: a model that can see an option
            // eventually uses it, and each refusal costs a round trip plus a confused retry. The
            // runtime gate in DispatchAsync stays in place as the same rule's second line of defence.
            var schema = ToolSchema.Object()
                .String("method", "Operation to run.", required: true, enumValues: Methods);
            if (ComputerUseDisturbancePolicy.AdvertisesSystemInput(!ComputerUse.BlockSystemInput))
            {
                schema.Boolean(
                    "useSystemInput",
                    "Level 1 (disruptive): drive the real system mouse/keyboard queue instead of "
                    + "posted window messages. Moves the user's pointer and requires the target in "
                    + "front. Use only when every lower-disturbance route was refused.",
                    defaultValue: false);
            }

            return new ToolDefinition(
                "cua",
                "Observe and operate desktop applications. Call cua_get_api_reference once for the method list. "
                + "To open an app (Edge, Notepad, …) call launchApp — do not click the taskbar. "
                + "Select an application with getApp, read its accessibility tree with getState, then act on that "
                + "snapshot's element ids (invoke/setValue/click/typeText/pressKey/scroll/drag). Re-read getState "
                + "after an action instead of reusing stale element ids.",
                schema
                    .Object(
                        "params",
                        "Method parameters: app, window, snapshot, elementId, x, y, toX/toY, text, key, modifiers, "
                        + "mouseButton, clickCount, deltaLinesX, deltaLinesY, query, selector, name, path, "
                        + "maxElements, maxDepth.",
                        ToolSchema.Object(additionalProperties: true).Build())
                    .Build(),
                RequiresApproval: true,
                Source: "computer-use",
                InvocationPolicy: ToolInvocationPolicy.Ask);
        }
    }

    public Task<ToolResult> InvokeAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken = default) =>
        ComputerUseToolHelper.InvokeAsync(async ct =>
        {
            var method = invocation.Arguments.GetString("method") ?? string.Empty;
            using var document = ParseParams(invocation.Arguments.GetRawJson("params"));
            var parameters = document?.RootElement;
            var session = handles.For(runContextAccessor.Current?.SessionId ?? "default");
            return await DispatchAsync(method, parameters, session, ct).ConfigureAwait(false);
        }, cancellationToken);

    private async Task<ToolResult> DispatchAsync(
        string method,
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
        => await DispatchAsync(method, parameters, session, inheritSystemInput: false, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Dispatches one operation, with an explicit statement of whether the system input queue was
    /// requested.
    ///
    /// <paramref name="inheritSystemInput"/> exists because <c>runCode</c> declares
    /// <c>useSystemInput</c> once at the program level, while each step only carries its own
    /// <c>params</c>. Without the flag a program that asked for system input silently ran at Level 4
    /// — the gate checked a parameter the step never had — and the audit trail reported a softer
    /// level than the operation ran at.
    /// </summary>
    private async Task<ToolResult> DispatchAsync(
        string method,
        JsonElement? parameters,
        CuaSessionHandles session,
        bool inheritSystemInput,
        CancellationToken cancellationToken)
    {
        // Second line of defence behind the schema: when system input is blocked the parameter is not
        // advertised, but a caller can still send it (a stale schema, a runCode step, a hand-written
        // request). Refusing here keeps the setting authoritative instead of advisory.
        var useSystemInput = inheritSystemInput || GetBool(parameters, "useSystemInput");
        var level = ComputerUseDisturbancePolicy.ForMethod(method);
        if (useSystemInput)
        {
            level = ComputerUseDisturbanceLevel.Level1SystemInput;
        }

        if (!ComputerUseDisturbancePolicy.IsAllowed(level, ComputerUse.BlockSystemInput))
        {
            return SystemInputBlocked(method, level);
        }

        if (DesktopMethods.Contains(method)
            && await EnforceConsentAsync(parameters, session, cancellationToken).ConfigureAwait(false) is { } blocked)
        {
            return blocked;
        }

        return method switch
        {
            "getCapabilities" => ToolResult.Success("Capabilities", CapabilitiesJson()),
            "listApps" => ToolResult.Success("Applications", SerializeApps(session)),
            "findApps" => await FindAppsAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "getApp" => await GetAppAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "listWindows" => await ListWindowsAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "getWindow" => await GetWindowAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "activate" => await ActivateWindowAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "show" => await ShowNoActivateAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "launchApp" => await LaunchAppAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "backgroundClick" => await BackgroundClickAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "backgroundText" => await BackgroundTextAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "getState" => await ReadStateAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "screenshot" => await ScreenshotAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            "invoke" => await ActAsync("invoke", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "setValue" => await ActAsync("set_value", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "performAction" => await PerformActionAsync(parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "selectText" => await ActAsync("select_text", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "click" => await ClickAsync(parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "typeText" => await ActAsync("type_text", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "pressKey" => await PressKeyAsync(parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "scroll" => await ScrollAsync(parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "drag" => await DragAsync(parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "mouseDown" => await ActAsync("mouse_down", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "mouseUp" => await ActAsync("mouse_up", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "keyDown" => await KeyHoldAsync("key_down", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "keyUp" => await KeyHoldAsync("key_up", parameters, session, useSystemInput, cancellationToken).ConfigureAwait(false),
            "releaseInputs" => await ReleaseInputsAsync(cancellationToken).ConfigureAwait(false),
            "runCode" => await RunProgramAsync(parameters, session, cancellationToken).ConfigureAwait(false),
            _ => Unsupported(method)
        };
    }

    /// <summary>
    /// Application-level consent, mirroring dsh: a refused application never reaches the desktop, and
    /// the first approved use records a grant so the same app is not offered again.
    /// </summary>
    private async Task<ToolResult?> EnforceConsentAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var app = ResolveApp(parameters, session);
        if (app is null)
        {
            // No application named: the host targets the display under the cursor.
            return null;
        }

        // Prefer the reusable executable path when the helper reported one; process name / title are
        // fallbacks for processes that refuse MainModule access.
        var appKey = !string.IsNullOrWhiteSpace(app.ExecutablePath)
            ? app.ExecutablePath!
            : string.IsNullOrWhiteSpace(app.ProcessName) ? app.Title : app.ProcessName;
        if (string.IsNullOrWhiteSpace(appKey))
        {
            return null;
        }

        var decision = await grants.DecideAsync(appKey, cancellationToken).ConfigureAwait(false);
        if (decision == CuaGrantDecision.Denied)
        {
            return ToolResult.Failure(
                "Computer Use blocked",
                JsonSerializer.Serialize(new
                {
                    code = "cua.app_denied",
                    message = $"Application `{app.Title}` is refused for computer use.",
                    hint = "Ask the user to re-enable it from Settings → Computer Use grants, then select the application again."
                }));
        }

        // Allowed / Unknown: do not record here. Allowed is written only when the approval card
        // returns Approve (see CuaApplicationApprovalGate.OnApprovalDecisionAsync). Recording on
        // Unknown used to treat "approval disabled" and "card not shown" as lasting consent.
        return null;
    }

    private static ToolResult Unsupported(string method) =>
        ToolResult.Failure(
            "Computer Use unsupported",
            JsonSerializer.Serialize(new
            {
                code = "cua.unsupported_method",
                message = $"`{method}` is not available in this build.",
                hint = "Call cua_get_api_reference for the supported method list, or use runCode to batch steps."
            }));

    // --- object selection -------------------------------------------------------------------

    /// <summary>
    /// Resolves an application by matching the live window list instead of minting a handle from the
    /// query string.
    ///
    /// The previous version accepted any text and returned a handle, so <c>getApp</c> always
    /// "succeeded" and the failure only surfaced later as a confusing <c>window_not_found</c> from
    /// <c>getState</c>. Matching real windows keeps the error where the mistake is.
    /// </summary>
    private async Task<ToolResult> FindAppsAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var query = ParamString(parameters, "query");
        if (string.IsNullOrWhiteSpace(query))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("query"));
        }

        await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false);

        var matches = session.Apps
            .Where(app =>
                !ComputerUseSelfChrome.IsTarget(app.Title, app.ProcessName)
                && ComputerUseWindowQuery.Matches(app.Title, app.ProcessName, query))
            .Select(app => new
            {
                id = app.Id,
                displayName = app.Title,
                processName = app.ProcessName,
                executablePath = app.ExecutablePath
            })
            .ToArray();

        return ToolResult.Success("Applications found", JsonSerializer.Serialize(matches));
    }

    private static ToolResult RejectSelfChrome() =>
        ToolResult.Failure(
            "Computer Use failed",
            JsonSerializer.Serialize(new
            {
                code = ComputerUseErrorCodes.SelfChromeTargeted,
                message = ComputerUseSelfChrome.RejectionMessage,
                hint = ComputerUseSelfChrome.RejectionHint
            }));

    private async Task<ToolResult> GetAppAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var selector = ParamString(parameters, "selector") ?? ParamString(parameters, "app");
        if (string.IsNullOrWhiteSpace(selector))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("selector"));
        }

        var processFilter = ParamString(parameters, "processName");

        // getApp("Computer Use") / Athlon.Agent.App always looks like a win — then every getState
        // aims at Athlon's own chrome. Refuse at selection so the mistake stays here.
        if (ComputerUseSelfChrome.IsTarget(selector, processFilter))
        {
            return RejectSelfChrome();
        }

        // Session handles from listApps / a prior getApp: treat app-N as an id, not a title.
        if (session.FindApp(selector) is { } byHandle)
        {
            if (ComputerUseSelfChrome.IsTarget(byHandle.Title, byHandle.ProcessName))
            {
                return RejectSelfChrome();
            }

            var handleWindow = session.GetOrAddWindow(byHandle);
            return SelectedAppResult(byHandle, handleWindow);
        }

        var refreshed = await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false);
        if (refreshed)
        {
            // Handle may have been registered by the refresh (same id reused for the same target).
            if (session.FindApp(selector) is { } afterRefresh)
            {
                if (ComputerUseSelfChrome.IsTarget(afterRefresh.Title, afterRefresh.ProcessName))
                {
                    return RejectSelfChrome();
                }

                return SelectedAppResult(afterRefresh, session.GetOrAddWindow(afterRefresh));
            }

            var match = session.Apps.FirstOrDefault(app =>
                !ComputerUseSelfChrome.IsTarget(app.Title, app.ProcessName)
                && MatchesProcessFilter(app.ProcessName, processFilter)
                && ComputerUseWindowQuery.Matches(app.Title, app.ProcessName, selector));
            if (match is null)
            {
                var known = session.Apps
                    .Where(app => !ComputerUseSelfChrome.IsTarget(app.Title, app.ProcessName))
                    .Select(app => app.Title)
                    .Where(title => !string.IsNullOrWhiteSpace(title))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(25)
                    .ToArray();

                return ToolResult.Failure(
                    "Computer Use failed",
                    JsonSerializer.Serialize(new
                    {
                        code = "cua.app_not_found",
                        message = $"No visible window matches `{selector}`.",
                        hint = "Call cua with method=listWindows to read the real window titles, then select one of them.",
                        windows = known
                    }));
            }

            return SelectedAppResult(match, session.GetOrAddWindow(match));
        }

        // No helper: fall back to the logical handle so window-targeted observation still works when
        // the target is named exactly (the resolution then happens against the live desktop).
        var processName = processFilter ?? string.Empty;
        if (ComputerUseSelfChrome.IsTarget(selector, processName))
        {
            return RejectSelfChrome();
        }

        var monitor = ParamInt(parameters, "monitorIndex");
        var app = session.GetOrAddApp(selector.Trim(), processName, monitor);
        var window = session.GetOrAddWindow(app);
        return SelectedAppResult(app, window);
    }

    private static ToolResult SelectedAppResult(CuaAppHandle app, CuaWindowHandle window) =>
        ToolResult.Success(
            "Application selected",
            JsonSerializer.Serialize(new
            {
                appHandle = app.Id,
                displayName = app.Title,
                processName = app.ProcessName,
                windowId = window.Id,
                hwnd = window.Hwnd == 0 ? null : (long?)window.Hwnd,
                executablePath = app.ExecutablePath
            }));

    private static bool MatchesProcessFilter(string? processName, string? processFilter) =>
        string.IsNullOrWhiteSpace(processFilter)
        || ComputerUseWindowQuery.MatchesProcessName(processName, processFilter);

    private static ToolResult ListWindows(JsonElement? parameters, CuaSessionHandles session)
    {
        var app = ResolveApp(parameters, session);
        if (app is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("app"));
        }

        var window = session.GetOrAddWindow(app);
        return ToolResult.Success("Windows", JsonSerializer.Serialize(new[]
        {
            new { windowId = window.Id, title = window.Title, processName = window.ProcessName }
        }));
    }

    private async Task<ToolResult> GetWindowAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var window = await ResolveWindowAsync(parameters, session, cancellationToken).ConfigureAwait(false);
        if (window is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("window"));
        }

        return ToolResult.Success(
            "Window",
            JsonSerializer.Serialize(new
            {
                windowId = window.Id,
                title = window.Title,
                processName = window.ProcessName,
                hwnd = window.Hwnd,
                processId = window.ProcessId
            }));
    }

    private static CuaAppHandle? ResolveApp(JsonElement? parameters, CuaSessionHandles session)
    {
        var appId = ParamString(parameters, "app") ?? ParamString(parameters, "appHandle");
        if (appId is not null && session.FindApp(appId) is { } app)
        {
            return app;
        }

        var windowId = ParamString(parameters, "window") ?? ParamString(parameters, "windowId");
        if (windowId is not null && session.FindWindow(windowId) is { } window)
        {
            return session.FindApp(window.AppId);
        }

        var selector = ParamString(parameters, "selector");
        return selector is null ? null : session.GetOrAddApp(selector.Trim(), string.Empty, null);
    }

    private static CuaWindowHandle? ResolveWindow(JsonElement? parameters, CuaSessionHandles session)
    {
        var windowId = ParamString(parameters, "window") ?? ParamString(parameters, "windowId");
        if (windowId is not null && session.FindWindow(windowId) is { } window)
        {
            return window;
        }

        return ResolveApp(parameters, session) is { } app ? session.GetOrAddWindow(app) : null;
    }

    /// <summary>
    /// Resolves the window a call targets: a session window id, an app handle/selector, or a raw
    /// hwnd. The hwnd path has to ask the helper for titles — a handle alone cannot name a window,
    /// and an unnamed window cannot become an observation target.
    /// </summary>
    private async Task<CuaWindowHandle?> ResolveWindowAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (ResolveWindow(parameters, session) is { } resolved)
        {
            return resolved;
        }

        if (ParamHwnd(parameters) is not { } hwnd)
        {
            return null;
        }

        return FindWindowByHwnd(session, hwnd)
            ?? (await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false)
                ? FindWindowByHwnd(session, hwnd)
                : null);
    }

    private static CuaWindowHandle? FindWindowByHwnd(CuaSessionHandles session, long hwnd) =>
        session.Windows.FirstOrDefault(window => window.Hwnd == hwnd);

    // --- observation ------------------------------------------------------------------------

    /// <summary>
    /// Real windows come from the helper process; the session-local handles stay as the fallback so a
    /// missing or stopped helper degrades instead of failing the call.
    /// </summary>
    private async Task<ToolResult> ListWindowsAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is not null)
        {
            try
            {
                var foregroundOnly = GetBool(parameters, "foregroundOnly");
                var includeMinimized = GetBool(parameters, "includeMinimized");
                var outcome = await helper
                    .CallAsync(
                        "listWindows",
                        new { foregroundOnly, includeMinimized },
                        TimeSpan.FromSeconds(10),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (outcome.Success)
                {
                    var filtered = FilterSelectableWindowsPayload(outcome.PayloadJson);
                    RegisterHelperWindows(filtered, session);
                    return ToolResult.Success("Windows", filtered);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fall through to the session-local handles.
            }
        }

        return ListWindows(parameters, session);
    }

    /// <summary>
    /// Refreshes the session's window handles from the helper, including minimized and tray windows.
    ///
    /// Returns false when no helper is available, so callers can tell "nothing matched the query" from
    /// "the desktop cannot be enumerated at all" — those two need very different guidance.
    /// </summary>
    private async Task<bool> RefreshWindowsAsync(
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return false;
        }

        try
        {
            var outcome = await helper
                .CallAsync(
                    "listWindows",
                    new { foregroundOnly = false, includeMinimized = true },
                    TimeSpan.FromSeconds(10),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!outcome.Success)
            {
                return false;
            }

            RegisterHelperWindows(
                FilterSelectableWindowsPayload(outcome.PayloadJson),
                session);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Drops Athlon's Computer Use chrome and tip/IME noise (HintWnd, tiny frames, …) from a helper
    /// <c>listWindows</c> payload so getApp/launchApp cannot latch onto a non-app HWND.
    /// </summary>
    private static string FilterSelectableWindowsPayload(string payloadJson)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (!document.RootElement.TryGetProperty("windows", out var windows)
                || windows.ValueKind != JsonValueKind.Array)
            {
                return payloadJson;
            }

            var kept = new List<JsonElement>();
            foreach (var window in windows.EnumerateArray())
            {
                if (window.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var title = ReadString(window, "title");
                var processName = ReadString(window, "processName");
                if (ComputerUseSelfChrome.IsTarget(title, processName))
                {
                    continue;
                }

                var width = (int)ReadInt64(window, "width");
                var height = (int)ReadInt64(window, "height");
                if (ComputerUseWindowNoise.ShouldHideFromSelection(title, width, height))
                {
                    continue;
                }

                kept.Add(window.Clone());
            }

            if (kept.Count == windows.GetArrayLength())
            {
                return payloadJson;
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.NameEquals("windows"))
                    {
                        writer.WritePropertyName(property.Name);
                        writer.WriteStartArray();
                        foreach (var window in kept)
                        {
                            window.WriteTo(writer);
                        }

                        writer.WriteEndArray();
                    }
                    else
                    {
                        property.WriteTo(writer);
                    }
                }

                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return payloadJson;
        }
    }

    /// <summary>
    /// Records the windows the helper reported so later calls can name them by handle. The handles
    /// carry the real hwnd, which is what window-targeted work and activation need.
    /// </summary>
    private static void RegisterHelperWindows(string payloadJson, CuaSessionHandles session)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (!document.RootElement.TryGetProperty("windows", out var windows)
                || windows.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var window in windows.EnumerateArray())
            {
                if (window.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var hwnd = ReadInt64(window, "hwnd");
                if (hwnd == 0)
                {
                    continue;
                }

                var title = ReadString(window, "title") ?? string.Empty;
                var processName = ReadString(window, "processName") ?? string.Empty;
                if (ComputerUseSelfChrome.IsTarget(title, processName))
                {
                    continue;
                }

                var width = (int)ReadInt64(window, "width");
                var height = (int)ReadInt64(window, "height");
                if (ComputerUseWindowNoise.ShouldHideFromSelection(title, width, height))
                {
                    continue;
                }

                var app = session.GetOrAddApp(
                    title,
                    processName,
                    monitorIndex: null,
                    executablePath: ReadString(window, "executablePath"));
                session.GetOrAddWindow(app, hwnd, (int)ReadInt64(window, "processId"));
            }
        }
        catch (JsonException)
        {
            // A malformed helper payload must not fail the call; the raw payload is still returned.
        }
    }

    /// <summary>
    /// Reads one helper payload property regardless of casing.
    ///
    /// The helper writes camelCase, but a helper binary that outlived a host update still writes
    /// PascalCase, and quietly folding that into "0" is what emptied the window handle table once
    /// already. Case-insensitive here means an older helper degrades to working, not to nothing.
    /// </summary>
    private static bool TryReadProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, string name) =>
        TryReadProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long ReadInt64(JsonElement element, string name) =>
        TryReadProperty(element, name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var parsed)
            ? parsed
            : 0;

    /// <summary>
    /// Starts an application by name or path without SendInput.
    ///
    /// Computer Use exclusive mode has no shell tool, and system pointer input is blocked by
    /// default — so "打开 Edge" cannot mean clicking the taskbar. Launching the executable is the
    /// Level-4 way to open an app. If it is already running, the existing window is selected and
    /// left in the background (no activate).
    /// </summary>
    private async Task<ToolResult> LaunchAppAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var request = ParamString(parameters, "name")
            ?? ParamString(parameters, "app")
            ?? ParamString(parameters, "selector")
            ?? ParamString(parameters, "path")
            ?? ParamString(parameters, "query");
        if (string.IsNullOrWhiteSpace(request))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("name"));
        }

        if (!ComputerUseLaunchTargets.TryResolve(
                request,
                out var fileName,
                out var arguments,
                out var processHint,
                out var forceNewWindow))
        {
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.launch_unresolved",
                    message = $"Could not resolve `{request}` to an executable.",
                    hint = "Pass a known app name (edge, chrome, notepad, …), a process name on PATH, "
                        + "or a full path to an .exe."
                }));
        }

        var grantKey = fileName;
        var decision = await grants.DecideAsync(grantKey, cancellationToken).ConfigureAwait(false);
        if (decision == CuaGrantDecision.Denied)
        {
            return ToolResult.Failure(
                "Computer Use blocked",
                JsonSerializer.Serialize(new
                {
                    code = "cua.app_denied",
                    message = $"Application `{request}` is refused for computer use.",
                    hint = "Ask the user to re-enable it from Settings → Computer Use grants, then launch again."
                }));
        }

        await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false);
        // Only reuse a real top-level window of the main process (msedge), never msedgewebview2.
        if (FindLaunchedPair(session, processHint) is { } already)
        {
            var observedAlready = await TryObserveLaunchedAsync(
                    session,
                    already.App,
                    already.Window,
                    cancellationToken)
                .ConfigureAwait(false);
            host.KeepAgentInForeground();
            return LaunchSuccess(
                launched: false,
                alreadyRunning: true,
                already.App,
                already.Window,
                observedAlready.SnapshotId,
                observedAlready.Observed);
        }

        // Remember who had focus so Edge/Chrome can be pushed back after ShellExecute steals it.
        var previousForeground = await TryReadForegroundHwndAsync(cancellationToken).ConfigureAwait(false);

        if (await TryStartProcessAsync(fileName, arguments, cancellationToken).ConfigureAwait(false) is { } startFailure)
        {
            return startFailure;
        }

        // Chromium can take a few seconds after --new-window before the frame is enumerable.
        var appeared = await WaitForLaunchedPairAsync(session, processHint, cancellationToken)
            .ConfigureAwait(false);

        // Startup-boost Edge often swallows a bare start; one more --new-window usually forces a frame.
        if (appeared is null && forceNewWindow)
        {
            var retryArgs = string.IsNullOrWhiteSpace(arguments)
                ? ComputerUseLaunchTargets.ChromiumNewWindowArgs
                : arguments;
            if (await TryStartProcessAsync(fileName, retryArgs, cancellationToken).ConfigureAwait(false) is { } retryFailure)
            {
                return retryFailure;
            }

            appeared = await WaitForLaunchedPairAsync(session, processHint, cancellationToken)
                .ConfigureAwait(false);
        }

        if (appeared is null)
        {
            var pending = session.GetOrAddApp(request.Trim(), processHint, monitorIndex: null);
            var pendingWindow = session.GetOrAddWindow(pending);
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.launch_no_window",
                    message = $"Started `{fileName}` but no visible `{processHint}` browser window appeared. "
                        + "Background msedge/msedgewebview2 processes do not count.",
                    hint = "Retry launchApp once. If it still fails, open Edge once from the taskbar so "
                        + "Windows finishes first-run, then ask again.",
                    processName = processHint,
                    appHandle = pending.Id,
                    windowId = pendingWindow.Id
                }));
        }

        // Put the user's previous window back on top so the browser stays in the background.
        if (previousForeground is > 0
            && previousForeground != appeared.Window.Hwnd)
        {
            await TryRestoreForegroundAsync(previousForeground.Value, cancellationToken)
                .ConfigureAwait(false);
        }

        var observed = await TryObserveLaunchedAsync(
                session,
                appeared.App,
                appeared.Window,
                cancellationToken)
            .ConfigureAwait(false);

        // Observe may leave Edge in front; always put 灵枢 back after launch capture.
        host.KeepAgentInForeground();

        return LaunchSuccess(
            launched: true,
            alreadyRunning: false,
            appeared.App,
            appeared.Window,
            observed.SnapshotId,
            observed.Observed);
    }

    /// <summary>App + native window found after launch / refresh — avoids nullable ValueTuple .App/.Window.</summary>
    private sealed record LaunchedPair(CuaAppHandle App, CuaWindowHandle Window);

    /// <summary>Result of the post-launch monitor capture.</summary>
    private readonly record struct LaunchObserveResult(bool Observed, string? SnapshotId);

    private static ToolResult LaunchSuccess(
        bool launched,
        bool alreadyRunning,
        CuaAppHandle app,
        CuaWindowHandle window,
        string? snapshotId,
        bool observed) =>
        ToolResult.Success(
            launched ? "Application launched" : "Application already running",
            JsonSerializer.Serialize(new
            {
                launched,
                alreadyRunning,
                windowVisible = true,
                observed,
                snapshotId,
                appHandle = app.Id,
                displayName = app.Title,
                processName = app.ProcessName,
                windowId = window.Id,
                hwnd = window.Hwnd,
                hint = observed
                    ? "Monitor shows this window. Prefer invoke/setValue/background*; do not activate browsers."
                    : "Window is ready but the first capture failed. Call getState with this hwnd/appHandle; do not activate."
            }));

    private async Task<long?> TryReadForegroundHwndAsync(CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return null;
        }

        try
        {
            var outcome = await helper
                .CallAsync(
                    CuaHelperMethods.ForegroundWindowIdentity,
                    new { },
                    TimeSpan.FromSeconds(5),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!outcome.Success)
            {
                return null;
            }

            using var document = JsonDocument.Parse(outcome.PayloadJson);
            var handle = ReadInt64(document.RootElement, "handle");
            return handle == 0 ? null : handle;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task TryRestoreForegroundAsync(long hwnd, CancellationToken cancellationToken)
    {
        if (helper is null || hwnd == 0)
        {
            return;
        }

        try
        {
            await helper
                .CallAsync(
                    CuaHelperMethods.ActivateWindow,
                    new { hwnd },
                    TimeSpan.FromSeconds(5),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort: a refused restore must not fail the launch.
        }
    }

    /// <summary>
    /// Captures the launched window by hwnd so the floating monitor updates immediately — launch
    /// alone never published a frame, which left the preview black while Edge sat in front.
    /// </summary>
    private async Task<LaunchObserveResult> TryObserveLaunchedAsync(
        CuaSessionHandles session,
        CuaAppHandle app,
        CuaWindowHandle window,
        CancellationToken cancellationToken)
    {
        var processName = string.IsNullOrWhiteSpace(window.ProcessName)
            ? app.ProcessName
            : window.ProcessName;

        // Edge often exposes a transient hwnd (0-size / destroyed splash) for a few hundred ms after
        // --new-window. Retry, then observe by process name alone so the monitor still gets a frame.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false);
                if (FindLaunchedPair(session, processName) is { } refreshed)
                {
                    app = refreshed.App;
                    window = refreshed.Window;
                }
            }

            try
            {
                var useHwnd = window.Hwnd != 0 && attempt < 4;
                var observation = await host.ObserveAsync(
                        new ComputerUseObserveRequest(
                            IncludeUiTree: false,
                            WindowTitle: ComputerUseWindowNoise.IsNoiseTitle(window.Title)
                                ? null
                                : window.Title,
                            WindowProcessName: string.IsNullOrWhiteSpace(processName)
                                ? null
                                : processName,
                            WindowHandle: useHwnd ? window.Hwnd : null),
                        cancellationToken)
                    .ConfigureAwait(false);

                var snapshot = session.SetSnapshot(
                    app.Id,
                    window.Id,
                    observation.FrameId,
                    observation.ForegroundWindowTitle,
                    observation.ForegroundProcessName,
                    new CuaFrameGeometry(
                        observation.Left,
                        observation.Top,
                        observation.Width,
                        observation.Height,
                        observation.ImageWidth,
                        observation.ImageHeight,
                        observation.DpiScale));
                return new LaunchObserveResult(true, snapshot.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Retry until the process-only attempts are exhausted.
            }
        }

        return new LaunchObserveResult(false, null);
    }

    private static async Task<ToolResult?> TryStartProcessAsync(
        string fileName,
        string? arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(arguments))
            {
                startInfo.Arguments = arguments;
            }

            using var started = Process.Start(startInfo);
            if (started is null)
            {
                return ToolResult.Failure(
                    "Computer Use failed",
                    JsonSerializer.Serialize(new
                    {
                        code = "cua.launch_failed",
                        message = $"Windows refused to start `{fileName}`.",
                        hint = "Check that the app is installed, or pass the full path to its .exe."
                    }));
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.launch_failed",
                    message = $"Could not start `{fileName}`: {ex.Message}",
                    hint = "Pass the full path to the executable if the name is not on PATH."
                }));
        }
    }

    private async Task<LaunchedPair?> WaitForLaunchedPairAsync(
        CuaSessionHandles session,
        string processHint,
        CancellationToken cancellationToken)
    {
        // Edge cold-start + DWM enumeration often needs >2s; keep this bounded.
        for (var attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false);
            if (FindLaunchedPair(session, processHint) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Picks a real top-level window for a launch target (with a native hwnd).
    ///
    /// Chromium aliases still require the main browser process so <c>msedgewebview2</c> is never
    /// treated as Edge. Other apps (Steam, Firefox, …) may match a titled helper such as
    /// <c>steamwebhelper</c> — otherwise launchApp restarts an already-running Steam and fails on
    /// a wrong Program Files path.
    /// </summary>
    private static LaunchedPair? FindLaunchedPair(
        CuaSessionHandles session,
        string processHint)
    {
        CuaWindowHandle? best = null;
        foreach (var window in session.Windows)
        {
            if (window.Hwnd == 0
                || ComputerUseWindowNoise.IsNoiseTitle(window.Title)
                || ComputerUseSelfChrome.IsTarget(window.Title, window.ProcessName)
                || !MatchesLaunchedWindow(window, processHint))
            {
                continue;
            }

            // Prefer a titled browser frame over an empty/about:blank-only ghost when both exist.
            if (best is null
                || window.Title.Length > best.Title.Length
                || (window.Title.Length == best.Title.Length && window.Hwnd > best.Hwnd))
            {
                best = window;
            }
        }

        if (best is null)
        {
            return null;
        }

        var app = session.FindApp(best.AppId)
            ?? session.GetOrAddApp(best.Title, best.ProcessName, monitorIndex: null);
        return new LaunchedPair(app, best);
    }

    private static bool MatchesLaunchedWindow(CuaWindowHandle window, string processHint) =>
        ComputerUseLaunchTargets.IsMainProcess(window.ProcessName, processHint)
        || (!ComputerUseLaunchTargets.RequiresMainProcessMatch(processHint)
            && ComputerUseWindowQuery.Matches(window.Title, window.ProcessName, processHint));

    /// <summary>
    /// Brings one window to the foreground. The native handle comes from <c>listWindows</c>, but the
    /// caller may also name the window by its session handle: handle ids stay session-local, so the
    /// translation to an hwnd has to happen here, against the table the helper filled in.
    /// </summary>
    private async Task<ToolResult> ActivateWindowAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return Unsupported("activate");
        }

        var hwnd = GetLong(parameters, "hwnd") ?? ResolveWindowHwnd(parameters, session);
        if (hwnd == 0 && await RefreshWindowsAsync(session, cancellationToken).ConfigureAwait(false))
        {
            hwnd = ResolveWindowHwnd(parameters, session);
        }

        if (hwnd == 0)
        {
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.missing_hwnd",
                    message = "activate needs a target window: pass the windowId from listWindows, or its hwnd.",
                    hint = "Call cua with method=listWindows (includeMinimized: true also lists tray windows), then activate the returned windowId."
                }));
        }

        // Edge/Chrome ignore most posted clicks; the previous recovery was activate + SendInput,
        // which put the browser on top of the user's work. Keep browsers behind: use show only when
        // minimized, otherwise stay on invoke / background* / setValue.
        var processName = ResolveProcessNameForHwnd(parameters, session, hwnd);
        if (ComputerUseBackgroundApps.PreferStayBackground(processName))
        {
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.activate_discouraged",
                    message = $"Refusing to activate '{processName}' so it stays in the background.",
                    hint = "If the window is minimized, call show (raises without focus). Otherwise use "
                        + "invoke/setValue on an elementId, or backgroundClick/backgroundText. Do not "
                        + "activate browsers by default.",
                    hwnd,
                    processName
                }));
        }

        var outcome = await helper
            .CallAsync("activateWindow", new { hwnd }, TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);
        if (!outcome.Success)
        {
            return ToolResult.Failure("Computer Use failed", outcome.PayloadJson);
        }

        // The helper answers with the window that actually ended up in front, not with the request.
        // Echoing success for a refused activation is how a run ends up aiming clicks at a window
        // that never came forward — the model has no way to tell the two apart.
        if (!ReadActivation(outcome.PayloadJson, out var foregroundTitle))
        {
            return ToolResult.Failure(
                "Computer Use failed",
                JsonSerializer.Serialize(new
                {
                    code = "cua.activate_refused",
                    message = string.IsNullOrWhiteSpace(foregroundTitle)
                        ? "Windows refused to bring that window to the foreground."
                        : $"Windows kept '{foregroundTitle}' in the foreground.",
                    hint = "Retry activate, or click the target window directly using coordinates from a fresh getState.",
                    hwnd
                }));
        }

        return ToolResult.Success("Window activated", outcome.PayloadJson);
    }

    private static bool ReadActivation(string payloadJson, out string? foregroundTitle)
    {
        foregroundTitle = null;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("foreground", out var foreground)
                && foreground.ValueKind == JsonValueKind.Object)
            {
                foregroundTitle = ReadString(foreground, "title");
            }

            return root.TryGetProperty("activated", out var activated)
                && activated.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Translates a session window handle into its native handle; 0 when it has none yet.</summary>
    private static long ResolveWindowHwnd(JsonElement? parameters, CuaSessionHandles session) =>
        ResolveWindow(parameters, session)?.Hwnd ?? 0;

    private static string? ResolveProcessNameForHwnd(
        JsonElement? parameters,
        CuaSessionHandles session,
        long hwnd)
    {
        if (FindWindowByHwnd(session, hwnd) is { ProcessName: { Length: > 0 } fromHwnd })
        {
            return fromHwnd;
        }

        if (ResolveWindow(parameters, session) is { ProcessName: { Length: > 0 } fromWindow })
        {
            return fromWindow;
        }

        return ResolveApp(parameters, session)?.ProcessName;
    }

    /// <summary>
    /// Raises a window above its peers without taking focus — dsh's "show, do not activate".
    ///
    /// The target becomes visible to the user while the agent's own window keeps the foreground, so
    /// observing and screenshotting a background app no longer yanks the desktop away.
    /// </summary>
    private async Task<ToolResult> ShowNoActivateAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return Unsupported("show");
        }

        if (await ResolveTargetHwndAsync(parameters, session, cancellationToken).ConfigureAwait(false) is not { } hwnd)
        {
            return MissingTargetWindow("show");
        }

        var outcome = await helper
            .CallAsync("showNoActivate", new { hwnd }, TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);
        return outcome.Success
            ? ToolResult.Success("Window raised without focus", outcome.PayloadJson)
            : ToolResult.Failure("Computer Use failed", outcome.PayloadJson);
    }

    /// <summary>
    /// Clicks a window through its message queue instead of the cursor, so the foreground does not
    /// move. <c>x</c>/<c>y</c> are desktop pixels (the same space as an observation's <c>desktop</c>
    /// rect), not screenshot pixels.
    /// </summary>
    private async Task<ToolResult> BackgroundClickAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return Unsupported("backgroundClick");
        }

        if (await ResolveTargetHwndAsync(parameters, session, cancellationToken).ConfigureAwait(false) is not { } hwnd)
        {
            return MissingTargetWindow("backgroundClick");
        }

        var x = ParamInt(parameters, "x") ?? ParamInt(parameters, "screenX");
        var y = ParamInt(parameters, "y") ?? ParamInt(parameters, "screenY");
        if (x is null || y is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("x"));
        }

        var outcome = await helper
            .CallAsync(
                "postClick",
                new
                {
                    hwnd,
                    screenX = x.Value,
                    screenY = y.Value,
                    button = ParamString(parameters, "mouseButton") ?? "left"
                },
                TimeSpan.FromSeconds(10),
                cancellationToken)
            .ConfigureAwait(false);
        if (!outcome.Success)
        {
            return ToolResult.Failure("Computer Use failed", outcome.PayloadJson);
        }

        return ReadFlag(outcome.PayloadJson, "clicked")
            ? ToolResult.Success("Background click dispatched", outcome.PayloadJson)
            : BackgroundInputRefused("backgroundClick", hwnd);
    }

    /// <summary>
    /// Types into a window through its message queue, one WM_CHAR per character, leaving the
    /// foreground alone. Reliable for Win32/WPF targets whose edit control already holds internal
    /// focus; applications with their own text stack may drop it, which is what the fallback hint is
    /// for.
    /// </summary>
    private async Task<ToolResult> BackgroundTextAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (helper is null)
        {
            return Unsupported("backgroundText");
        }

        var text = ParamString(parameters, "text") ?? ParamString(parameters, "value");
        if (string.IsNullOrEmpty(text))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("text"));
        }

        if (await ResolveTargetHwndAsync(parameters, session, cancellationToken).ConfigureAwait(false) is not { } hwnd)
        {
            return MissingTargetWindow("backgroundText");
        }

        var outcome = await helper
            .CallAsync("postText", new { hwnd, text }, TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);
        if (!outcome.Success)
        {
            return ToolResult.Failure("Computer Use failed", outcome.PayloadJson);
        }

        return ReadFlag(outcome.PayloadJson, "typed")
            ? ToolResult.Success("Background text dispatched", outcome.PayloadJson)
            : BackgroundInputRefused("backgroundText", hwnd);
    }

    /// <summary>Native handle of whatever window the call named: hwnd parameter, session handle, or app.</summary>
    private async Task<long?> ResolveTargetHwndAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (ParamHwnd(parameters) is { } explicitHwnd)
        {
            return explicitHwnd;
        }

        var window = await ResolveWindowAsync(parameters, session, cancellationToken).ConfigureAwait(false);
        return window is { Hwnd: > 0 } ? window.Hwnd : null;
    }

    private static bool ReadFlag(string payloadJson, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ToolResult MissingTargetWindow(string method) =>
        ToolResult.Failure(
            "Computer Use failed",
            JsonSerializer.Serialize(new
            {
                code = "cua.missing_window",
                message = $"{method} needs a window: pass hwnd, a windowId from listWindows, or an app selector.",
                hint = "Call cua with method=listWindows, then repeat the call with that hwnd."
            }));

    /// <summary>
    /// The message never reached the target's input stack. Posting is the cheaper, non-stealing path,
    /// so the next move is the one that always works: foreground input.
    /// </summary>
    private static ToolResult BackgroundInputRefused(string method, long hwnd) =>
        ToolResult.Failure(
            "Computer Use failed",
            JsonSerializer.Serialize(new
            {
                code = "cua.background_input_refused",
                message = $"The application ignored a posted {method} message.",
                hint = "Use activate (or show) on that hwnd, then click/typeText normally.",
                hwnd
            }));

    private static bool GetBool(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Refusal for a request that needs the system input queue while that route is switched off.
    ///
    /// The message names the setting and the alternative on purpose: a caller told only "denied" would
    /// reissue the same call, which is the retry loop this whole level scheme exists to stop.
    /// </summary>
    private static ToolResult SystemInputBlocked(string method, ComputerUseDisturbanceLevel level) =>
        ToolResult.Failure(
            "Computer Use failed",
            JsonSerializer.Serialize(new
            {
                code = "cua.system_input_blocked",
                message = $"`{method}` asked for system mouse/keyboard input "
                    + $"({ComputerUseDisturbancePolicy.ToWireValue(level)}), which is disabled.",
                hint = "Use the window-targeted routes instead: invoke/setValue on an elementId, "
                    + "click/typeText against the window, or backgroundClick/backgroundText. "
                    + "Ask the user to enable system input in Computer Use settings if nothing else works.",
                level = ComputerUseDisturbancePolicy.ToWireValue(level)
            }));

    private static long? GetLong(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var parsed)
            ? parsed
            : null;

    private async Task<ToolResult> ReadStateAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var (observation, snapshot) = await ObserveAsync(parameters, session, includeTree: true, cancellationToken)
            .ConfigureAwait(false);
        return ComputerUseToolHelper.FromObservation(
            "Desktop observed",
            observation,
            new { snapshotId = snapshot.Id, appHandle = snapshot.AppId, windowId = snapshot.WindowId });
    }

    private async Task<ToolResult> ScreenshotAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        var (observation, snapshot) = await ObserveAsync(parameters, session, includeTree: false, cancellationToken)
            .ConfigureAwait(false);
        return ComputerUseToolHelper.FromObservation(
            "Screenshot captured",
            observation,
            new { snapshotId = snapshot.Id, image = new { width = observation.ImageWidth, height = observation.ImageHeight } });
    }

    private async Task<(ComputerUseObservation Observation, CuaSnapshotHandle Snapshot)> ObserveAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool includeTree,
        CancellationToken cancellationToken)
    {
        var window = await ResolveWindowAsync(parameters, session, cancellationToken).ConfigureAwait(false);
        var app = window is not null ? session.FindApp(window.AppId) : ResolveApp(parameters, session);

        // Resolving to a window is what makes this a *targeted* observation: the capture crops to
        // it and the pointer freshness gates stop demanding that the observed foreground never
        // moves — which is exactly what a request that targets nothing cannot promise.
        var title = string.IsNullOrWhiteSpace(window?.Title) ? app?.Title : window!.Title;
        var processName = !string.IsNullOrWhiteSpace(window?.ProcessName)
            ? window!.ProcessName
            : app?.ProcessName;

        var observation = await host.ObserveAsync(
            new ComputerUseObserveRequest(
                includeTree,
                ParamInt(parameters, "maxDepth") ?? ComputerUse.DefaultMaxTreeDepth,
                // The model may ask for a 400-node tree on a window whose useful controls number in
                // the dozens. The cap keeps the traversal and the tokens bounded; the result reports
                // the cap so a genuinely deep app can raise it in settings.
                Math.Min(
                    ParamInt(parameters, "maxElements") ?? ComputerUse.DefaultMaxNodes,
                    ComputerUse.ObserveNodeCap),
                app?.MonitorIndex,
                title,
                string.IsNullOrWhiteSpace(processName) ? null : processName,
                // The handle the caller named, independent of whether it could be resolved into a
                // session window. Passing it is what keeps `getState(hwnd: …)` aimed at that window:
                // the host prefers the handle over the title, so an unresolved title no longer drops
                // the observation onto the cursor monitor — the frame that showed the agent's own
                // shell while the model believed it was looking at the target app.
                WindowHandle: ParamHwnd(parameters)),
            cancellationToken).ConfigureAwait(false);

        var snapshot = session.SetSnapshot(
            app?.Id,
            window?.Id,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            new CuaFrameGeometry(
                observation.Left,
                observation.Top,
                observation.Width,
                observation.Height,
                observation.ImageWidth,
                observation.ImageHeight,
                observation.DpiScale));
        return (observation, snapshot);
    }

    // --- actions ----------------------------------------------------------------------------

    private async Task<ToolResult> ActAsync(
        string action,
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var snapshot = ResolveSnapshot(parameters, session);
        if (snapshot is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingSnapshot());
        }

        var (imageX, imageY) = Pixel(parameters);
        var request = new ComputerUseInteractRequest(
            snapshot.FrameId,
            action,
            ParamString(parameters, "elementId") ?? ParamString(parameters, "element"),
            Text: ParamString(parameters, "text") ?? ParamString(parameters, "value"),
            ImageX: imageX,
            ImageY: imageY,
            ForceSystemInput: forceSystemInput,
            ConfirmRisk: GetBool(parameters, "confirmRisk"));

        // A stale frame is not a user error the model can reason about: by the time it reads the
        // message and re-observes, its coordinates describe a desktop that has already moved on.
        // Observed runs burned whole turns on this — nine consecutive 0 ms failures retrying one
        // frame id. Re-observe once here and retry, so the caller always acts on a live frame.
        ComputerUseObservation observation;
        try
        {
            observation = await host.InteractAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ComputerUseException ex) when (IsStaleFrame(ex))
        {
            var (refreshed, refreshedSnapshot) = await ObserveAsync(
                parameters,
                session,
                includeTree: true,
                cancellationToken).ConfigureAwait(false);
            // Pixel coordinates describe a picture, so replaying them blindly would click the new
            // desktop with the old picture's units. They are still safe to replay when the refreshed
            // frame has the same geometry: then image (x, y) names the same physical point, and the
            // run continues instead of handing the model back its own coordinates.
            //
            // This is the branch that used to deadlock runs. It returned `retried: false` with no
            // action taken, the model reissued the same coordinates, and every step failed the same
            // way — the session logs show eight consecutive identical clicks. Element ids belong to
            // the refreshed snapshot, so they are re-resolved rather than carried over.
            var hasImagePoint = imageX is not null || imageY is not null;
            if (hasImagePoint && !HasSameFrameGeometry(snapshot, refreshedSnapshot))
            {
                // Downgrade the channel instead of repeating it. The refreshed tree already knows
                // which control sits under the old pixel, and an element click does not depend on
                // the picture's geometry at all — so the run continues even though the frame moved.
                // Without this the caller got its own coordinates back and reissued them; session
                // logs show eight identical failures in a row.
                if (FreshElementUnderPoint(refreshed, imageX, imageY) is { } elementId)
                {
                    request = request with
                    {
                        FrameId = refreshed.FrameId,
                        ElementId = elementId,
                        ImageX = null,
                        ImageY = null,
                        ForceSystemInput = forceSystemInput
                    };
                    observation = await host
                        .InteractAsync(request, cancellationToken)
                        .ConfigureAwait(false);

                    var downgraded = session.SetSnapshot(
                        refreshedSnapshot.AppId,
                        refreshedSnapshot.WindowId,
                        observation.FrameId,
                        observation.ForegroundWindowTitle,
                        observation.ForegroundProcessName,
                        GeometryOf(observation));
                    return ComputerUseToolHelper.FromObservation(
                        "Desktop action completed",
                        observation,
                        new
                        {
                            snapshotId = downgraded.Id,
                            retried_on_element = elementId,
                            level = observation.DisturbanceLevel
                                ?? ComputerUseDisturbancePolicy.ToWireValue(
                                    ComputerUseDisturbanceLevel.Level4WindowTargeted),
                            background_input = observation.BackgroundInput ?? false
                        });
                }

                return ToolResult.Failure(
                    "Computer Use failed",
                    JsonSerializer.Serialize(new
                    {
                        code = "stale_frame",
                        message = $"The frame expired before {action} ran, so its image coordinates "
                            + "no longer describe this desktop.",
                        hint = "A fresh observation was taken but its geometry differs and no element "
                            + "sits under those coordinates, so they do not map onto it. Read the new "
                            + "frame and retry with its coordinates, or pass elementId to target a "
                            + "control by name. Do not reissue the same pixel coordinates.",
                        retried = false,
                        // Named so the caller knows which rungs remain rather than guessing: the whole
                        // point of the order is that a repeated attempt is never the answer.
                        remaining_levels = RemainingLevelsAfter(ComputerUseDisturbanceLevel.Level4WindowTargeted),
                        frame_id = refreshed.FrameId,
                        snapshotId = refreshedSnapshot.Id
                    }));
            }

            request = request with
            {
                FrameId = refreshed.FrameId,
                ElementId = ParamString(parameters, "elementId") ?? ParamString(parameters, "element"),
                ForceSystemInput = forceSystemInput
            };
            observation = await host.InteractAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var next = session.SetSnapshot(
            snapshot.AppId,
            snapshot.WindowId,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            GeometryOf(observation));
        return ActionResult(observation, next.Id, forceSystemInput);
    }

    /// <summary>
    /// True for the host's stale-frame refusals. Matched on the error code, not the message text: the
    /// message is user-facing prose that may be reworded, while the code is a contract.
    /// </summary>
    private static bool IsStaleFrame(ComputerUseException ex) =>
        string.Equals(ex.Code, "stale_frame", StringComparison.OrdinalIgnoreCase);

    private async Task<ToolResult> ClickAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var button = ParamString(parameters, "mouseButton") ?? "left";
        var count = ParamInt(parameters, "clickCount") ?? 1;
        var action = button == "right" ? "right_click" : count > 1 ? "double_click" : "click";
        return await ActAsync(action, parameters, session, forceSystemInput, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ToolResult> PressKeyAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var key = ParamString(parameters, "key");
        if (string.IsNullOrWhiteSpace(key))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("key"));
        }

        var modifiers = ParamStringArray(parameters, "modifiers");
        var expression = modifiers.Count == 0 ? key : $"{string.Join('+', modifiers)}+{key}";
        var snapshot = ResolveSnapshot(parameters, session);
        if (snapshot is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingSnapshot());
        }

        var observation = await host.InteractAsync(
            new ComputerUseInteractRequest(
                snapshot.FrameId,
                modifiers.Count == 0 ? "key" : "hotkey",
                ParamString(parameters, "elementId"),
                Text: null,
                Key: expression,
                ForceSystemInput: forceSystemInput,
                ConfirmRisk: GetBool(parameters, "confirmRisk")),
            cancellationToken).ConfigureAwait(false);
        var next = session.SetSnapshot(
            snapshot.AppId,
            snapshot.WindowId,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            GeometryOf(observation));
        return ActionResult(observation, next.Id, forceSystemInput);
    }

    /// <summary>
    /// Holds or releases keys without the automatic release a <c>pressKey</c> performs, which is what
    /// chorded drags and modifier-held selections need.
    /// </summary>
    private async Task<ToolResult> KeyHoldAsync(
        string action,
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var key = ParamString(parameters, "key");
        if (string.IsNullOrWhiteSpace(key))
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("key"));
        }

        var modifiers = ParamStringArray(parameters, "modifiers");
        var expression = modifiers.Count == 0 ? key : $"{string.Join('+', modifiers)}+{key}";
        var snapshot = ResolveSnapshot(parameters, session);
        if (snapshot is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingSnapshot());
        }

        var observation = await host.InteractAsync(
            new ComputerUseInteractRequest(
                snapshot.FrameId,
                action,
                ParamString(parameters, "elementId"),
                Text: null,
                Key: expression,
                ForceSystemInput: forceSystemInput,
                ConfirmRisk: GetBool(parameters, "confirmRisk")),
            cancellationToken).ConfigureAwait(false);
        var next = session.SetSnapshot(
            snapshot.AppId,
            snapshot.WindowId,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            GeometryOf(observation));
        return ActionResult(observation, next.Id, forceSystemInput);
    }

    /// <summary>
    /// Releases everything a held-input action left down. Works without a snapshot on purpose: it is
    /// the cleanup call for a program that failed halfway.
    /// </summary>
    private async Task<ToolResult> ReleaseInputsAsync(CancellationToken cancellationToken)
    {
        await host.ReleaseInputsAsync(cancellationToken).ConfigureAwait(false);
        return ToolResult.Success(
            "Input released",
            JsonSerializer.Serialize(new { released = true }));
    }

    private async Task<ToolResult> ScrollAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var deltaLines = ParamInt(parameters, "deltaLinesY") ?? ParamInt(parameters, "delta") ?? 0;
        if (deltaLines == 0)
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("deltaLinesY"));
        }

        var snapshot = ResolveSnapshot(parameters, session);
        if (snapshot is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingSnapshot());
        }

        var (imageX, imageY) = Pixel(parameters);
        var observation = await host.InteractAsync(
            new ComputerUseInteractRequest(
                snapshot.FrameId,
                "scroll",
                ParamString(parameters, "elementId"),
                ScrollDelta: deltaLines * 120,
                ImageX: imageX,
                ImageY: imageY,
                ForceSystemInput: forceSystemInput,
                ConfirmRisk: GetBool(parameters, "confirmRisk")),
            cancellationToken).ConfigureAwait(false);
        var next = session.SetSnapshot(
            snapshot.AppId,
            snapshot.WindowId,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            GeometryOf(observation));
        return ActionResult(observation, next.Id, forceSystemInput);
    }

    private async Task<ToolResult> DragAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var snapshot = ResolveSnapshot(parameters, session);
        if (snapshot is null)
        {
            return ToolResult.Failure("Computer Use failed", MissingSnapshot());
        }

        var (imageX, imageY) = Pixel(parameters);
        var request = new ComputerUseInteractRequest(
            snapshot.FrameId,
            "drag",
            ParamString(parameters, "elementId"),
            ImageX: imageX,
            ImageY: imageY,
            EndImageX: ParamInt(parameters, "toX"),
            EndImageY: ParamInt(parameters, "toY"),
            ForceSystemInput: forceSystemInput,
            ConfirmRisk: GetBool(parameters, "confirmRisk"));
        var observation = await host.InteractAsync(request, cancellationToken).ConfigureAwait(false);
        var next = session.SetSnapshot(
            snapshot.AppId,
            snapshot.WindowId,
            observation.FrameId,
            observation.ForegroundWindowTitle,
            observation.ForegroundProcessName,
            GeometryOf(observation));
        return ActionResult(observation, next.Id, forceSystemInput);
    }

    private async Task<ToolResult> PerformActionAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        bool forceSystemInput,
        CancellationToken cancellationToken)
    {
        var name = ParamString(parameters, "action") ?? ParamString(parameters, "name");
        return name switch
        {
            "invoke" or "focus" => await ActAsync("invoke", parameters, session, forceSystemInput, cancellationToken)
                .ConfigureAwait(false),
            "click" => await ActAsync("click", parameters, session, forceSystemInput, cancellationToken)
                .ConfigureAwait(false),
            "setValue" or "setText" => await ActAsync("set_value", parameters, session, forceSystemInput, cancellationToken)
                .ConfigureAwait(false),
            "selectText" => await ActAsync("select_text", parameters, session, forceSystemInput, cancellationToken)
                .ConfigureAwait(false),
            _ => Unsupported(name ?? "performAction")
        };
    }

    private static ToolResult ActionResult(
        ComputerUseObservation observation,
        string snapshotId,
        bool forceSystemInput) =>
        ComputerUseToolHelper.FromObservation(
            "Desktop action completed",
            observation,
            new
            {
                snapshotId,
                level = observation.DisturbanceLevel
                    ?? ComputerUseDisturbancePolicy.ToWireValue(
                        ComputerUseDisturbancePolicy.ForInteraction(forceSystemInput)),
                background_input = observation.BackgroundInput ?? false
            });

    // --- program mode -----------------------------------------------------------------------

    /// <summary>
    /// Maximum steps one <c>runCode</c> call executes. A program is a convenience, not a scripting
    /// runtime, so the cap keeps a runaway batch from holding the desktop indefinitely.
    /// </summary>
    private const int MaxProgramSteps = 100;

    private const int MaxProgramRepeat = 50;

    private const int MaxProgramContentChars = 1500;

    private sealed record ProgramStep(
        int Index,
        string Method,
        bool Ok,
        string? Summary,
        string? Detail);

    /// <summary>
    /// The dsh <c>cua_run_code</c> equivalent: several <c>cua</c> calls in one tool round trip.
    ///
    /// dsh hands the model a real script runtime. This build ships no scripting engine, so a program
    /// is a declared step list: each step names a <c>cua</c> method plus its params, and every step
    /// goes through the same dispatch path as a direct call. That means the per-application consent
    /// gate and the snapshot bookkeeping still apply, and the point of <c>run_code</c> — collapsing a
    /// multi-step interaction into one call — is preserved without inventing a language to sandbox.
    /// </summary>
    private async Task<ToolResult> RunProgramAsync(
        JsonElement? parameters,
        CuaSessionHandles session,
        CancellationToken cancellationToken)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("steps", out var steps)
            || steps.ValueKind != JsonValueKind.Array)
        {
            return ToolResult.Failure("Computer Use failed", MissingParameter("steps"));
        }

        // A failed step usually invalidates whatever the next step assumed, so stop by default.
        var stopOnError = !(root.TryGetProperty("stopOnError", out var stopElement)
            && stopElement.ValueKind == JsonValueKind.False);

        // Declared once for the whole program; carried into every step so the gate and the audit trail
        // see the level the program actually asked for.
        var programSystemInput = GetBool(parameters, "useSystemInput");

        var records = new List<ProgramStep>();
        var executed = 0;
        var failed = 0;
        var stoppedEarly = false;

        foreach (var step in steps.EnumerateArray())
        {
            if (executed >= MaxProgramSteps)
            {
                stoppedEarly = true;
                break;
            }

            if (step.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var method = ParamString(step, "method");
            if (string.IsNullOrWhiteSpace(method))
            {
                records.Add(new ProgramStep(
                    executed++,
                    "(missing method)",
                    false,
                    null,
                    "Each step needs a `method`."));
                failed++;
                if (stopOnError)
                {
                    stoppedEarly = true;
                    break;
                }

                continue;
            }

            if (string.Equals(method, "runCode", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Failure(
                    "Computer Use failed",
                    JsonSerializer.Serialize(new
                    {
                        code = "cua.invalid_args",
                        message = "`runCode` cannot call itself.",
                        hint = "Inline the nested steps instead."
                    }));
            }

            var stepParameters = step.TryGetProperty("params", out var declared)
                && declared.ValueKind == JsonValueKind.Object
                    ? (JsonElement?)declared
                    : null;
            var repeat = Math.Clamp(ParamInt(step, "repeat") ?? 1, 1, MaxProgramRepeat);

            for (var iteration = 0; iteration < repeat && executed < MaxProgramSteps; iteration++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.Equals(method, "wait", StringComparison.OrdinalIgnoreCase))
                {
                    var delay = Math.Clamp(ParamInt(stepParameters, "ms") ?? 250, 0, 10_000);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    records.Add(new ProgramStep(executed++, method, true, $"waited {delay} ms", null));
                    continue;
                }

                var result = await DispatchAsync(
                        method,
                        stepParameters,
                        session,
                        inheritSystemInput: programSystemInput,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (result.Succeeded)
                {
                    records.Add(new ProgramStep(
                        executed++,
                        method,
                        true,
                        result.Summary,
                        TruncateProgramContent(result.Content)));
                    continue;
                }

                records.Add(new ProgramStep(
                    executed++,
                    method,
                    false,
                    result.Summary,
                    TruncateProgramContent(result.Error)));
                failed++;
                if (stopOnError)
                {
                    stoppedEarly = true;
                    break;
                }
            }

            if (stoppedEarly)
            {
                break;
            }
        }

        var payload = JsonSerializer.Serialize(
            new
            {
                executed,
                failed,
                stopped_early = stoppedEarly,
                steps = records.Select(record => new
                {
                    index = record.Index,
                    method = record.Method,
                    ok = record.Ok,
                    summary = record.Summary,
                    detail = record.Detail
                })
            },
            new JsonSerializerOptions { WriteIndented = true });

        return failed == 0
            ? ToolResult.Success($"Program completed ({executed} step(s))", payload)
            : ToolResult.Failure($"Program stopped after {failed} failed step(s)", payload);
    }

    /// <summary>Keeps one step's payload from dominating the whole program result.</summary>
    private static string? TruncateProgramContent(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return content;
        }

        return content.Length <= MaxProgramContentChars
            ? content
            : string.Concat(content.AsSpan(0, MaxProgramContentChars), "… (truncated)");
    }

    private static CuaSnapshotHandle? ResolveSnapshot(JsonElement? parameters, CuaSessionHandles session)
    {
        var snapshotId = ParamString(parameters, "snapshot") ?? ParamString(parameters, "snapshotId");
        if (snapshotId is not null && session.FindSnapshot(snapshotId) is { } explicitSnapshot)
        {
            return explicitSnapshot;
        }

        var app = ResolveApp(parameters, session);
        return session.LatestSnapshot(app?.Id);
    }

    // --- helpers ----------------------------------------------------------------------------

    private static JsonDocument? ParseParams(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : JsonDocument.Parse(raw);

    private static string? ParamString(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.ToString(),
            _ => null
        };
    }

    private static int? ParamInt(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    /// <summary>
    /// Reads a native window handle from <c>hwnd</c>, or from <c>window</c> when the caller passed the
    /// object form <c>{ "hwnd": 123 }</c> instead of a session window id.
    ///
    /// Accepting the raw handle matters: a caller that only has <c>listWindows</c> output in hand
    /// should be able to observe and activate that window without first minting a session handle.
    /// </summary>
    private static long? ParamHwnd(JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        if (ReadHwnd(element, "hwnd") is { } direct)
        {
            return direct;
        }

        return element.TryGetProperty("window", out var window) ? ReadHwnd(window, "hwnd") : null;
    }

    private static long? ReadHwnd(JsonElement element, string name)
    {
        if (!TryReadProperty(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) && number != 0 => number,
            JsonValueKind.String when long.TryParse(value.GetString(), out var parsed) && parsed != 0 => parsed,
            _ => null
        };
    }

    private static List<string> ParamStringArray(JsonElement? parameters, string name)
    {
        var result = new List<string>();
        if (parameters is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in value.EnumerateArray())
        {
            var text = item.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                result.Add(text);
            }
        }

        return result;
    }

    private static (int? X, int? Y) Pixel(JsonElement? parameters) =>
        (ParamInt(parameters, "x"), ParamInt(parameters, "y"));

    /// <summary>
    /// Geometry of an observation, for the snapshot that will describe it.
    ///
    /// Every <c>SetSnapshot</c> call has to carry this. A snapshot without geometry cannot be compared
    /// against a later frame, so the downgrade path in <see cref="ActAsync"/> silently disabled itself
    /// after the first ordinary action — the feature was present but unreachable.
    /// </summary>
    private static CuaFrameGeometry GeometryOf(ComputerUseObservation observation) =>
        new(
            observation.Left,
            observation.Top,
            observation.Width,
            observation.Height,
            observation.ImageWidth,
            observation.ImageHeight,
            observation.DpiScale);

    /// <summary>
    /// True when a refreshed observation describes the same picture geometry as the frame the
    /// caller's pixel coordinates came from.
    ///
    /// Only geometry is compared, not identity: a click at image point (x, y) resolves to the same
    /// physical point whenever the frame covers the same rectangle at the same scale, so the action
    /// stays correct even though the frame was replaced. When the rectangle or the downscale changed,
    /// the same numbers name a different place and the action must not be replayed.
    /// </summary>
    private static bool HasSameFrameGeometry(CuaSnapshotHandle? previous, CuaSnapshotHandle refreshed)
    {
        // A caller with no recorded geometry has nothing to compare against, so the replay is refused:
        // guessing "probably the same" is how a click lands somewhere plausible but wrong.
        if (previous?.Geometry is not { } before || refreshed.Geometry is not { } after)
        {
            return false;
        }

        return before.IsSameAs(after);
    }

    /// <summary>
    /// The disturbance levels a caller may still escalate to after <paramref name="used"/> failed,
    /// in the order the policy prescribes.
    ///
    /// Reported in the failure payload so the next step is a different channel rather than the same
    /// call again. Level 1 is filtered out unless the setting allows it, so the list never invites a
    /// route the gate would refuse.
    /// </summary>
    private List<string> RemainingLevelsAfter(ComputerUseDisturbanceLevel used)
    {
        var remaining = new List<string>();
        var passedUsed = false;
        foreach (var level in ComputerUseDisturbancePolicy.RetryOrder)
        {
            if (!passedUsed)
            {
                passedUsed = level == used;
                continue;
            }

            if (ComputerUseDisturbancePolicy.IsAllowed(level, ComputerUse.BlockSystemInput))
            {
                remaining.Add(ComputerUseDisturbancePolicy.ToWireValue(level));
            }
        }

        return remaining;
    }

    /// <summary>
    /// The element sitting under an old screenshot pixel in the refreshed frame's tree, if any.
    ///
    /// Returns null when either coordinate is missing or nothing matched; both mean "no element
    /// route by which to downgrade", and the caller then reports the failure instead of guessing.
    /// </summary>
    private static string? FreshElementUnderPoint(
        ComputerUseObservation refreshed,
        int? imageX,
        int? imageY)
    {
        if (imageX is not int x || imageY is not int y)
        {
            return null;
        }

        return ComputerUseElementHitTest.FindAt(refreshed.UiTreeJson, x, y)?.ElementId;
    }

    private static string MissingParameter(string name) =>
        JsonSerializer.Serialize(new
        {
            code = "cua.invalid_args",
            message = $"`{name}` is required.",
            hint = "Call cua_get_api_reference for the method list and required parameters."
        });

    private static string MissingSnapshot() =>
        JsonSerializer.Serialize(new
        {
            code = "cua.no_snapshot",
            message = "No accessibility snapshot exists for that application yet.",
            hint = "Call getState (or screenshot) on the app/window first; element ids belong to a snapshot."
        });

    private static string SerializeApps(CuaSessionHandles session) =>
        JsonSerializer.Serialize(
            session.Apps.Select(app => new { id = app.Id, displayName = app.Title, processName = app.ProcessName }));

    private string CapabilitiesJson()
    {
        var backgroundInput = helper is not null;
        var systemInputAllowed = ComputerUseDisturbancePolicy.AdvertisesSystemInput(!ComputerUse.BlockSystemInput);
        return JsonSerializer.Serialize(new
        {
            appLevelAccessibility = false,
            windowLevelAccessibility = true,
            keyboard = new[] { "app", "window" },
            systemInput = systemInputAllowed,
            backgroundInput,
            screenshot = true,
            show = true,
            activate = true,
            mouse = new[] { "click", "doubleClick", "rightClick", "scroll", "drag" },
            notes = new[]
            {
                "Window handles carry real hwnds when the Computer Use helper is running.",
                "listApps reports applications selected in this session; getApp resolves against the live window list.",
                "runCode batches several cua steps into one call; each step still needs app consent.",
                "show raises without focus; activate takes the foreground — prefer show/background*/invoke first.",
                "launchApp starts an executable by name/path without SendInput — use it to open Edge instead of clicking the taskbar.",
                backgroundInput
                    ? "backgroundInput is available: posted window messages do not move the system pointer."
                    : "backgroundInput is unavailable without Athlon.Agent.CuaHelper; window-targeted clicks will refuse rather than silently use SendInput.",
                "Not in this build: mouseMove, toggleMouse, paste, sendKeyEvent."
            }
        });
    }
}

/// <summary>
/// Static reference the model pulls once per run instead of paying for the whole method surface in
/// the tool schema, mirroring dsh's <c>cua_get_api_reference</c>.
/// </summary>
public sealed class CuaApiReferenceTool : IAgentTool, IComputerUseTool
{
    public ToolDefinition Definition { get; } = new(
        "cua_get_api_reference",
        "Read the `cua` method list, required parameters, and coordinate rules. Call once before the "
        + "first cua call of a run.",
        ToolSchema.Object().Build(),
        Source: "computer-use");

    public Task<ToolResult> InvokeAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ToolResult.Success("Computer Use API reference", Reference));

    private const string Reference =
        """
        cua(method, params) — one tool, every desktop operation.

        Objects
          getCapabilities()                                  -> platform capabilities
          listApps()                                         -> apps selected in this session
          findApps({ query })                                -> matches against the real window list ([] when none)
          getApp({ selector, processName?, monitorIndex? })  -> { appHandle, windowId }
          listWindows({ app?, foregroundOnly?, includeMinimized? })
                                                             -> real windows; includeMinimized also
                                                                lists minimized/tray windows
          getWindow({ window })                              -> { windowId, title }
          activate({ window? | hwnd? })                      -> brings that window to the foreground
          show({ window? | hwnd? })                          -> raises it WITHOUT taking focus
          launchApp({ name | path })                         -> starts an app (edge, chrome, notepad, full .exe path)
                                                                without SendInput; reuses an existing window
                                                                when already running (no activate)
          backgroundClick({ window? | hwnd?, x, y })         -> posts a click; foreground untouched
          backgroundText({ window? | hwnd?, text })          -> posts characters; foreground untouched
            backgroundClick x/y are desktop pixels, not screenshot pixels.

        Observation
          getState({ app?, window?, hwnd?, maxDepth?, maxElements? })
                                                             -> { snapshotId, ui_tree, desktop, image }
          screenshot({ app?, window?, hwnd? })                 -> { snapshotId, image } + screenshot attachment
            Passing any of app/window/hwnd targets the capture at that window. Targets accept a
            session handle (appHandle / windowId) or the raw hwnd from listWindows.

        Accessibility actions (elementId from the latest getState)
          invoke({ snapshot?, elementId })
          setValue({ snapshot?, elementId, value })
          performAction({ snapshot?, elementId, action, value? })   action: invoke | setValue | focus
          selectText({ snapshot?, elementId, text })

        Input
          typeText({ text })
          pressKey({ key, modifiers? })         e.g. key=ENTER, key=S, modifiers=[CTRL]
          click({ elementId? , x?, y?, mouseButton?, clickCount? })
          scroll({ elementId?, x?, y?, deltaLinesY })
          drag({ x, y, toX, toY, elementId? })

        Program mode (the cua_run_code equivalent)
          runCode({ steps: [{ method, params?, repeat? }], stopOnError? })
            Runs several cua calls in one tool round trip and returns one record per step.
            method=wait with params={ ms } pauses instead of calling the desktop.
            repeat runs one step more than once (max 50); a program stops at 100 steps.
            Every step still passes the application consent gate, so a program cannot
            reach an app a direct call would have been refused.

        Reset
          cua_reset()   (its own tool, not a cua method)
            Discards this session's app/window/snapshot handles and releases any held mouse button
            or key. Application approvals are KEPT — the same app is not asked about again. Use it
            when stale handles are confusing a task, or after a run failed part-way.

        Signals the host decides (do not re-judge these yourself)
          screen_changed / step_status=settled   the attached picture is already the new desktop.
                                                 Do not call getState only to refresh it. Call getState
                                                 when you need new element ids.
          step_status=unchanged / screen_changed=false
                                                 the action did not move the target. Do not call getState.
                                                 Pick a different control, or stop.
          step_done=true                         a value write was read back. Do not re-observe to check
                                                 that the text landed.
          frame_unchanged=true                   getState repeated the previous snapshot. The picture is
                                                 omitted on purpose. Do not describe it again.
          confirmation_required                  send, delete, purchase, or a password field. Call the
                                                 same method again with confirmRisk:true. That asks the
                                                 user. An application grant does not cover it. Do not
                                                 set confirmRisk before this refusal.
          stale_target                           the control's role, label or bounds moved. getState,
                                                 then use the new element id.

        Rules
          - Element ids belong to one snapshot. After step_status=settled, call getState before
            using element ids. After step_status=unchanged, do not retry that same action.
          - x/y are screenshot pixels from the observation's image.width/height; never UI-tree bounds.
          - Prefer elementId over pixels when the target exists in the tree.
          - Use runCode when a task needs several steps in a row; it saves a round trip each.
          - After activate, observe again: the observation made before it is stale by definition.
          - Click into a window that is not in front only after activate reports activated=true.
          - Prefer elementId actions and show/background* first: they never take the foreground, so
            the user keeps working in the other window. Reach for activate when one of them is
            refused or the app ignores posted input.

        Disturbance levels (least disruptive first — always start at the top)
          4  window_targeted  invoke/setValue/element clicks/posted window input. Never touches focus
                              or the real pointer. DEFAULT: every action starts here.
          3  show             raises a minimized window without focusing it.
          2  activate         takes the foreground; the user loses their current window.
          1  system_input     drives the real mouse/keyboard queue. When settings allow it,
                              `useSystemInput: true` is advertised; the host also auto-escalates once
                              if a posted click leaves the frame unchanged (Steam / CEF / games).
          Escalate when the lower level was refused or step_status=unchanged on a canvas/game UI.
          Prefer invoke/setValue over click/typeText when the tree exposes the control. Prefer show
          over activate for minimized windows. For Steam/games expect empty trees — use pixels +
          system input rather than giving up after one soft click.

          - To open an application, call launchApp — do not click the taskbar.
          - Not available in this build: mouseMove, toggleMouse, paste, sendKeyEvent.
          - Approvals are per application (executable path when known, otherwise process name), not
            per session. cua_reset clears handles only; grants remain.
        """;
}

/// <summary>
/// Clears this session's program state: app, window and snapshot handles plus any held input.
///
/// <para>
/// Deliberately separate from the grant store. Handles are program state — an <c>app-3</c> only means
/// something to the code that captured it, and after a reset the model simply selects the app again.
/// A grant is a user decision, so resetting a run must never quietly withdraw consent the user gave
/// nor quietly re-grant one they refused. That separation is why this is its own tool rather than a
/// <c>cua</c> method: the two lifetimes are different, and an operation that took a snapshot frame id
/// could not be called when there is no frame left.
/// </para>
/// <para>
/// Also releases held mouse buttons and keys. A run that failed mid-drag leaves the desktop with a
/// button down, and the reset is the natural place to promise the caller a clean slate.
/// </para>
/// </summary>
public sealed class CuaResetTool(
    IComputerUseAutomationHost host,
    CuaHandleStore handles,
    IAgentRunContextAccessor runContextAccessor) : IAgentTool, IComputerUseTool
{
    public ToolDefinition Definition { get; } = new(
        ToolNames.CuaReset,
        "Discard this session's Computer Use program state: app/window/snapshot handles and any held "
        + "mouse button or key. Application approvals are kept, so the same app does not need to be "
        + "approved again. Use when handles are confusing a task or a run failed part-way.",
        ToolSchema.Object().Build(),
        Source: "computer-use");

    public async Task<ToolResult> InvokeAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken = default) =>
        await ComputerUseToolHelper.InvokeAsync(async ct =>
        {
            var session = handles.For(runContextAccessor.Current?.SessionId ?? "default");
            var apps = session.Apps.Count;
            var windows = session.Windows.Count;

            session.Clear();

            // Held input cleanup is best-effort: a run that reached reset after the helper died must
            // still get its handles cleared, so a failed release is reported rather than thrown.
            string? releaseError = null;
            try
            {
                await host.ReleaseInputsAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                releaseError = ex.Message;
            }

            return ToolResult.Success(
                "Computer Use state reset",
                JsonSerializer.Serialize(new
                {
                    cleared = new { apps, windows },
                    inputReleased = releaseError is null,
                    inputReleaseError = releaseError,
                    // Stated explicitly so a caller cannot mistake this for a consent revocation.
                    approvalsKept = true
                }));
        }, cancellationToken);
}

public static class ComputerUseToolHelper
{
    public static async Task<ToolResult> InvokeAsync(
        Func<CancellationToken, Task<ToolResult>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolResult.Failure("Computer Use failed", FormatError(ex));
        }
    }

    public static string FormatError(Exception ex)
    {
        var (code, message, hint) = MapError(ex);
        return JsonSerializer.Serialize(new { code, message, hint });
    }

    public static ToolResult FromObservation(string summary, ComputerUseObservation observation, object? extra = null) =>
        ToolResult.Success(
            summary,
            BuildObservationJson(observation, extra),
            imageAttachments: observation.Screenshot is null ? null : [observation.Screenshot]);

    /// <summary>
    /// Serializes the observation envelope. The <c>ui_tree</c> is emitted verbatim (already one node
    /// per line) while the envelope stays indented, which keeps node data readable without the
    /// per-property indentation that used to dominate the payload size.
    /// </summary>
    private static string BuildObservationJson(ComputerUseObservation observation, object? extra)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();

            if (extra is not null)
            {
                foreach (var property in JsonSerializer.SerializeToElement(extra).EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    property.Value.WriteTo(writer);
                }
            }

            writer.WriteString("frame_id", observation.FrameId);

            writer.WritePropertyName("desktop");
            writer.WriteStartObject();
            writer.WriteNumber("left", observation.Left);
            writer.WriteNumber("top", observation.Top);
            writer.WriteNumber("width", observation.Width);
            writer.WriteNumber("height", observation.Height);
            writer.WriteNumber("dpi_scale", observation.DpiScale);
            writer.WriteEndObject();

            writer.WritePropertyName("image");
            writer.WriteStartObject();
            writer.WriteNumber("width", observation.ImageWidth);
            writer.WriteNumber("height", observation.ImageHeight);
            writer.WriteEndObject();

            writer.WritePropertyName("cursor");
            writer.WriteStartObject();
            writer.WriteNumber("x", observation.CursorX);
            writer.WriteNumber("y", observation.CursorY);
            writer.WriteEndObject();

            writer.WritePropertyName("foreground_window");
            writer.WriteStartObject();
            writer.WriteString("title", observation.ForegroundWindowTitle);
            writer.WriteString("process", observation.ForegroundProcessName);
            writer.WriteEndObject();

            if (observation.AppliedAction is null)
            {
                writer.WriteNull("action");
            }
            else
            {
                writer.WritePropertyName("action");
                WriteActionPayload(writer, observation);
            }

            if (!string.IsNullOrWhiteSpace(observation.ResolvedVia))
            {
                writer.WriteString("resolved_via", observation.ResolvedVia);
            }

            if (!string.IsNullOrWhiteSpace(observation.DisturbanceLevel))
            {
                writer.WriteString("level", observation.DisturbanceLevel);
            }

            if (observation.BackgroundInput is { } background)
            {
                writer.WriteBoolean("background_input", background);
            }

            if (observation.ScreenChanged is { } screenChanged)
            {
                writer.WriteBoolean("screen_changed", screenChanged);
            }

            if (observation.FrameUnchanged is { } frameUnchanged)
            {
                writer.WriteBoolean("frame_unchanged", frameUnchanged);
            }

            if (!string.IsNullOrWhiteSpace(observation.StepStatus))
            {
                writer.WriteString("step_status", observation.StepStatus);
            }

            if (observation.StepDone is { } stepDone)
            {
                writer.WriteBoolean("step_done", stepDone);
            }

            writer.WritePropertyName("ui_tree");
            WriteUiTree(writer, observation.UiTreeJson);

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Writes the UI tree without re-indenting it. The host already produces one node per line, so
    /// the text is valid JSON that can be passed through with <see cref="Utf8JsonWriter.WriteRawValue(string, bool)"/>.
    /// Falls back to a JSON string when the payload is not valid JSON.
    /// </summary>
    private static void WriteUiTree(Utf8JsonWriter writer, string? uiTreeJson)
    {
        if (string.IsNullOrWhiteSpace(uiTreeJson))
        {
            writer.WriteStartArray();
            writer.WriteEndArray();
            return;
        }

        var trimmed = uiTreeJson.TrimStart();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                writer.WriteRawValue(uiTreeJson, skipInputValidation: false);
                return;
            }
            catch (JsonException)
            {
                // Fall through to the string form below.
            }
        }

        writer.WriteStringValue(uiTreeJson);
    }

    private static void WriteActionPayload(Utf8JsonWriter writer, ComputerUseObservation observation)
    {
        writer.WriteStartObject();
        writer.WriteString("name", observation.AppliedAction);
        if (observation.UsedElementId is null)
        {
            writer.WriteNull("used_element_id");
        }
        else
        {
            writer.WriteString("used_element_id", observation.UsedElementId);
        }

        if (observation.ResolvedX is not int rx || observation.ResolvedY is not int ry)
        {
            writer.WriteNull("resolved_point");
            writer.WriteEndObject();
            return;
        }

        var (imageX, imageY) = ComputerUseCoordinateMapper.PhysicalToImage(
            rx,
            ry,
            observation.Left,
            observation.Top,
            observation.Width,
            observation.Height,
            observation.ImageWidth,
            observation.ImageHeight);

        writer.WritePropertyName("resolved_point");
        writer.WriteStartObject();
        writer.WriteNumber("physical_x", rx);
        writer.WriteNumber("physical_y", ry);
        writer.WriteNumber("image_x", imageX);
        writer.WriteNumber("image_y", imageY);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static (string Code, string Message, string Hint) MapError(Exception ex) =>
        ex switch
        {
            ComputerUseException cu => (cu.Code, cu.Message, cu.Hint),
            ArgumentException => ("invalid_args", ex.Message, "Fix the tool arguments and retry."),
            TimeoutException => (
                "uia_timeout",
                ex.Message,
                "The desktop did not respond. Call cua with method=getState before retrying."),
            _ when ex.Message.Contains("stale_frame", StringComparison.OrdinalIgnoreCase) =>
                (
                    "stale_frame",
                    ex.Message,
                    "That observation is void. Call cua with method=getState, then act on the new snapshot."),
            _ when ex.Message.Contains("outside the observed monitor", StringComparison.OrdinalIgnoreCase) =>
                (
                    "off_monitor",
                    ex.Message,
                    "Coordinates must stay inside the observed frame. Call cua with method=getState."),
            _ => (
                "tool.execution_failed",
                ex.Message,
                "Call cua with method=getState to re-read the desktop, then retry.")
        };
}
