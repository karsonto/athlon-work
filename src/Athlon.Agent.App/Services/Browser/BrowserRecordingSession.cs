using System.Collections.Concurrent;
using System.Text.Json;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Infrastructure.Browser;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Browser;

/// <summary>Live capture of user actions and network traffic for one Browser tab.</summary>
internal sealed class BrowserRecordingSession : IDisposable
{
    private readonly CoreWebView2 _webView;
    private readonly BrowserRecordingFileStore _store;
    private readonly string _sessionId;
    private readonly string _recordingId;
    private readonly ConcurrentDictionary<string, NetworkCapture> _network = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _oopifSessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _oopifFrameIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _recentActions = new(StringComparer.Ordinal);
    private readonly List<(string EventName, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> Handler)> _subscriptions = [];
    private readonly List<CoreWebView2Frame> _frames = [];
    private readonly ConcurrentBag<Task> _pendingBodies = [];
    private long _seq;
    private bool _disposed;
    private bool _recorderEnabled;
    private string? _documentScriptId;
    private string? _recordScript;

    public BrowserRecordingSession(
        CoreWebView2 webView,
        BrowserRecordingFileStore store,
        string sessionId,
        string recordingId)
    {
        _webView = webView;
        _store = store;
        _sessionId = sessionId;
        _recordingId = recordingId;
    }

    public string RecordingId => _recordingId;

    public async Task StartAsync()
    {
        _store.Start(_sessionId, _recordingId, _webView.Source);
        Append(new BrowserRecordingStep(
            NextSeq(),
            NowMs(),
            "navigate",
            "start",
            _webView.Source,
            _webView.DocumentTitle,
            null, null, null, null, null, null, null, null, null));

        _recordScript = BrowserAutomationHost.TryLoadRecordHostScript();
        if (string.IsNullOrWhiteSpace(_recordScript))
        {
            throw new InvalidOperationException("Browser recording script is missing.");
        }

        await CallAsync(null, "Network.enable", "{}").ConfigureAwait(true);
        await CallAsync(null, "Runtime.enable", "{}").ConfigureAwait(true);
        await CallAsync(null, "Page.enable", "{}").ConfigureAwait(true);
        await CallAsync(null, "Runtime.addBinding", JsonSerializer.Serialize(new { name = BrowserRecordingCdp.BindingName }))
            .ConfigureAwait(true);

        Subscribe("Network.requestWillBeSent", OnRequestWillBeSent);
        Subscribe("Network.responseReceived", OnResponseReceived);
        Subscribe("Network.loadingFinished", (json, sessionId) => _ = OnLoadingFinishedAsync(json, sessionId));
        Subscribe("Network.loadingFailed", OnLoadingFailed);
        Subscribe("Runtime.consoleAPICalled", OnConsole);
        Subscribe("Runtime.exceptionThrown", OnException);
        Subscribe("Runtime.bindingCalled", OnBindingCalled);
        Subscribe("Target.attachedToTarget", (json, sessionId) => { _ = OnAttachedToTargetAsync(json); });
        Subscribe("Target.detachedFromTarget", OnDetachedFromTarget);

        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.FrameCreated += OnFrameCreated;

        _documentScriptId = await _webView.AddScriptToExecuteOnDocumentCreatedAsync(_recordScript).ConfigureAwait(true);
        await CallAsync(null, "Target.setAutoAttach", BrowserRecordingCdp.AutoAttachJson).ConfigureAwait(true);
        await SetRecorderEnabledAsync(true).ConfigureAwait(true);
        await InjectExistingChildFramesAsync().ConfigureAwait(true);
    }

    public async Task StopAsync()
    {
        await SetRecorderEnabledAsync(false).ConfigureAwait(true);
        try
        {
            await Task.WhenAll(_pendingBodies.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }
        catch
        {
            // Persist whatever bodies finished.
        }

        _store.Stop(_sessionId, _recordingId);
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var (eventName, handler) in _subscriptions)
        {
            try
            {
                _webView.GetDevToolsProtocolEventReceiver(eventName).DevToolsProtocolEventReceived -= handler;
            }
            catch
            {
                // Best-effort.
            }
        }

        _subscriptions.Clear();
        _webView.WebMessageReceived -= OnWebMessageReceived;
        _webView.NavigationCompleted -= OnNavigationCompleted;
        _webView.FrameCreated -= OnFrameCreated;
        foreach (var frame in _frames)
        {
            DetachFrame(frame);
        }

        _frames.Clear();

        if (!string.IsNullOrWhiteSpace(_documentScriptId))
        {
            try
            {
                _webView.RemoveScriptToExecuteOnDocumentCreated(_documentScriptId);
            }
            catch
            {
                // Best-effort.
            }
        }

        _ = CallAsync(null, "Target.setAutoAttach", """{"autoAttach":false,"waitForDebuggerOnStart":false,"flatten":true}""");
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e) =>
        TryAppendActionMessage(e.TryGetWebMessageAsString());

    private void OnFrameWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e) =>
        TryAppendActionMessage(e.TryGetWebMessageAsString());

    private void OnBindingCalled(string json, string sessionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!string.Equals(GetString(root, "name"), BrowserRecordingCdp.BindingName, StringComparison.Ordinal))
            {
                return;
            }

            TryAppendActionMessage(GetString(root, "payload"));
        }
        catch
        {
            // Ignore malformed CDP payloads.
        }
    }

    private void TryAppendActionMessage(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || json.IndexOf("athlon-record", StringComparison.Ordinal) < 0)
            {
                return;
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!string.Equals(GetString(root, "source"), "athlon-record", StringComparison.Ordinal))
            {
                return;
            }

            var timestamp = root.TryGetProperty("t", out var tEl) && tEl.TryGetInt64(out var t) ? t : NowMs();
            var action = GetString(root, "action");
            var url = GetString(root, "url");
            var selector = GetString(root, "selector");
            var value = GetString(root, "value");
            var dedup = BrowserRecordingCdp.ActionDedupKey(timestamp, action, url, selector, value);
            if (!_recentActions.TryAdd(dedup, 0))
            {
                return;
            }

            if (_recentActions.Count > 4000)
            {
                _recentActions.Clear();
            }

            var inFrame = root.TryGetProperty("frame", out var frameEl) && frameEl.ValueKind == JsonValueKind.True;
            Append(new BrowserRecordingStep(
                NextSeq(),
                timestamp,
                GetString(root, "kind") ?? "action",
                action,
                url,
                GetString(root, "title"),
                GetString(root, "role"),
                GetString(root, "name"),
                GetString(root, "text"),
                selector,
                value,
                null, null, null, null,
                inFrame ? url : null));
        }
        catch
        {
            // Ignore malformed page messages.
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            return;
        }

        Append(new BrowserRecordingStep(
            NextSeq(),
            NowMs(),
            "navigate",
            "load",
            _webView.Source,
            _webView.DocumentTitle,
            null, null, null, null, null, null, null, null, null));
        _ = ResumeAfterNavigationAsync();
    }

    private async Task ResumeAfterNavigationAsync()
    {
        await SetRecorderEnabledAsync(true).ConfigureAwait(true);
        await InjectExistingChildFramesAsync().ConfigureAwait(true);
    }

    private void OnFrameCreated(object? sender, CoreWebView2FrameCreatedEventArgs e)
    {
        var frame = e.Frame;
        _frames.Add(frame);
        frame.WebMessageReceived += OnFrameWebMessageReceived;
        frame.Destroyed += OnFrameDestroyed;
        frame.NavigationCompleted += OnFrameNavigationCompleted;
        _ = EnableFrameRecorderAsync(frame);
    }

    private void OnFrameDestroyed(object? sender, object e)
    {
        if (sender is CoreWebView2Frame frame)
        {
            DetachFrame(frame);
            _frames.Remove(frame);
        }
    }

    private void OnFrameNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is CoreWebView2Frame frame && e.IsSuccess)
        {
            _ = EnableFrameRecorderAsync(frame);
        }
    }

    private void DetachFrame(CoreWebView2Frame frame)
    {
        try
        {
            frame.WebMessageReceived -= OnFrameWebMessageReceived;
            frame.Destroyed -= OnFrameDestroyed;
            frame.NavigationCompleted -= OnFrameNavigationCompleted;
        }
        catch
        {
            // Frame may already be destroyed.
        }
    }

    private async Task EnableFrameRecorderAsync(CoreWebView2Frame frame)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_recordScript))
        {
            return;
        }

        try
        {
            if (frame.IsDestroyed() != 0)
            {
                return;
            }

            await frame.ExecuteScriptAsync(_recordScript).ConfigureAwait(true);
            await frame.ExecuteScriptAsync(
                    "window.__athlonRecord && window.__athlonRecord.setEnabled(" + (_recorderEnabled ? "true" : "false") + ")")
                .ConfigureAwait(true);
        }
        catch
        {
            // Frame may still be loading.
        }
    }

    private async Task OnAttachedToTargetAsync(string json)
    {
        if (!BrowserRecordingCdp.TryReadAttachedTarget(
                json,
                out var sessionId,
                out var targetId,
                out var targetType,
                out _,
                out var waitingForDebugger)
            || !BrowserRecordingCdp.IsChildTarget(targetType))
        {
            if (waitingForDebugger && !string.IsNullOrEmpty(sessionId))
            {
                await CallAsync(sessionId, "Runtime.runIfWaitingForDebugger", "{}").ConfigureAwait(true);
            }

            return;
        }

        _oopifSessions[sessionId] = targetId;
        _oopifFrameIds[targetId] = 0;
        try
        {
            await CallAsync(sessionId, "Network.enable", "{}").ConfigureAwait(true);
            await CallAsync(sessionId, "Runtime.enable", "{}").ConfigureAwait(true);
            await CallAsync(sessionId, "Page.enable", "{}").ConfigureAwait(true);
            await CallAsync(sessionId, "Runtime.addBinding", JsonSerializer.Serialize(new { name = BrowserRecordingCdp.BindingName }))
                .ConfigureAwait(true);
            await CallAsync(sessionId, "Target.setAutoAttach", BrowserRecordingCdp.AutoAttachJson).ConfigureAwait(true);
            await InjectRecorderAsync(sessionId, isolatedContextId: null).ConfigureAwait(true);
            await RememberOopifFramesAsync(sessionId).ConfigureAwait(true);
        }
        catch
        {
            // Target may have detached during setup.
        }
        finally
        {
            if (waitingForDebugger)
            {
                try
                {
                    await CallAsync(sessionId, "Runtime.runIfWaitingForDebugger", "{}").ConfigureAwait(true);
                }
                catch
                {
                    // Best-effort.
                }
            }
        }
    }

    private void OnDetachedFromTarget(string json, string sessionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var detachedSession = GetString(doc.RootElement, "sessionId") ?? sessionId;
            if (!string.IsNullOrEmpty(detachedSession) && _oopifSessions.TryRemove(detachedSession, out var targetId))
            {
                _oopifFrameIds.TryRemove(targetId, out _);
            }
        }
        catch
        {
            // Ignore malformed CDP payloads.
        }
    }

    private async Task RememberOopifFramesAsync(string sessionId)
    {
        try
        {
            var treeJson = await CallAsync(sessionId, "Page.getFrameTree", "{}").ConfigureAwait(true);
            foreach (var frameId in ReadFrameTreeIds(treeJson))
            {
                _oopifFrameIds[frameId] = 0;
            }
        }
        catch
        {
            // Frame tree is optional for capture.
        }
    }

    private async Task InjectExistingChildFramesAsync()
    {
        try
        {
            var treeJson = await CallAsync(null, "Page.getFrameTree", "{}").ConfigureAwait(true);
            using var doc = JsonDocument.Parse(treeJson);
            if (!doc.RootElement.TryGetProperty("frameTree", out var tree))
            {
                return;
            }

            await InjectChildFramesAsync(tree, isRoot: true).ConfigureAwait(true);
        }
        catch
        {
            // Existing frames can still be covered after the next navigation.
        }
    }

    private async Task InjectChildFramesAsync(JsonElement tree, bool isRoot)
    {
        if (!isRoot
            && tree.TryGetProperty("frame", out var frame)
            && frame.TryGetProperty("id", out var idEl)
            && idEl.ValueKind == JsonValueKind.String)
        {
            var frameId = idEl.GetString();
            if (!string.IsNullOrEmpty(frameId) && !_oopifFrameIds.ContainsKey(frameId))
            {
                await InjectIsolatedFrameAsync(frameId).ConfigureAwait(true);
            }
        }

        if (!tree.TryGetProperty("childFrames", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var child in children.EnumerateArray())
        {
            await InjectChildFramesAsync(child, isRoot: false).ConfigureAwait(true);
        }
    }

    private async Task InjectIsolatedFrameAsync(string frameId)
    {
        try
        {
            var created = await CallAsync(
                    null,
                    "Page.createIsolatedWorld",
                    JsonSerializer.Serialize(new
                    {
                        frameId,
                        worldName = BrowserRecordingCdp.IsolatedWorld,
                        grantUniveralAccess = false
                    }))
                .ConfigureAwait(true);
            using var doc = JsonDocument.Parse(created);
            if (!doc.RootElement.TryGetProperty("executionContextId", out var ctxEl) || !ctxEl.TryGetInt32(out var contextId))
            {
                return;
            }

            await CallAsync(
                    null,
                    "Runtime.addBinding",
                    JsonSerializer.Serialize(new
                    {
                        name = BrowserRecordingCdp.BindingName,
                        executionContextName = BrowserRecordingCdp.IsolatedWorld
                    }))
                .ConfigureAwait(true);
            await InjectRecorderAsync(null, contextId).ConfigureAwait(true);
        }
        catch
        {
            // Cross-origin frames are injected through their own CDP session.
        }
    }

    private async Task InjectRecorderAsync(string? sessionId, int? isolatedContextId)
    {
        if (string.IsNullOrWhiteSpace(_recordScript))
        {
            return;
        }

        var enable = "window.__athlonRecord && window.__athlonRecord.setEnabled(" + (_recorderEnabled ? "true" : "false") + ")";
        if (isolatedContextId is int contextId)
        {
            await CallAsync(sessionId, "Runtime.evaluate", JsonSerializer.Serialize(new { expression = _recordScript, contextId }))
                .ConfigureAwait(true);
            await CallAsync(sessionId, "Runtime.evaluate", JsonSerializer.Serialize(new { expression = enable, contextId }))
                .ConfigureAwait(true);
            return;
        }

        if (!string.IsNullOrEmpty(sessionId))
        {
            await CallAsync(
                    sessionId,
                    "Page.addScriptToEvaluateOnNewDocument",
                    JsonSerializer.Serialize(new { source = _recordScript + ";" + enable + ";" }))
                .ConfigureAwait(true);
        }

        await CallAsync(sessionId, "Runtime.evaluate", JsonSerializer.Serialize(new { expression = _recordScript }))
            .ConfigureAwait(true);
        await CallAsync(sessionId, "Runtime.evaluate", JsonSerializer.Serialize(new { expression = enable }))
            .ConfigureAwait(true);
    }

    private void OnRequestWillBeSent(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var frameId = GetString(root, "frameId");
        if (BrowserRecordingCdp.ShouldSkipParentFrameEvent(sessionId, frameId, FrameIdSet()))
        {
            return;
        }

        var key = BrowserRecordingCdp.NetworkKey(sessionId, requestId);
        var capture = _network.GetOrAdd(key, id => new NetworkCapture { RequestId = id, CdpRequestId = requestId, SessionId = sessionId });
        capture.ResourceType = GetString(root, "type") ?? capture.ResourceType;
        capture.FrameUrl = GetString(root, "documentURL") ?? capture.FrameUrl;
        capture.TimestampMs = NowMs();
        if (root.TryGetProperty("request", out var request))
        {
            capture.Method = GetString(request, "method") ?? capture.Method;
            capture.Url = GetString(request, "url") ?? capture.Url;
            capture.RequestBody = GetString(request, "postData") ?? capture.RequestBody;
            capture.RequestHeaders = ParseHeaders(request, "headers");
        }
    }

    private void OnResponseReceived(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        var key = string.IsNullOrWhiteSpace(requestId) ? null : BrowserRecordingCdp.NetworkKey(sessionId, requestId);
        if (key is null || !_network.TryGetValue(key, out var capture))
        {
            return;
        }

        capture.ResourceType = GetString(root, "type") ?? capture.ResourceType;
        if (root.TryGetProperty("response", out var response))
        {
            capture.Status = response.TryGetProperty("status", out var statusEl) && statusEl.TryGetInt32(out var status)
                ? status
                : capture.Status;
            capture.MimeType = GetString(response, "mimeType") ?? capture.MimeType;
            capture.ResponseHeaders = ParseHeaders(response, "headers");
            capture.Url = GetString(response, "url") ?? capture.Url;
        }
    }

    private async Task OnLoadingFinishedAsync(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        var key = string.IsNullOrWhiteSpace(requestId) ? null : BrowserRecordingCdp.NetworkKey(sessionId, requestId);
        if (key is null || !_network.TryGetValue(key, out var capture))
        {
            return;
        }

        if (root.TryGetProperty("encodedDataLength", out var lenEl) && lenEl.TryGetInt64(out var len))
        {
            capture.ResponseBodyBytes = (int)Math.Min(len, int.MaxValue);
        }

        var task = FetchBodyAndPersistAsync(capture);
        _pendingBodies.Add(task);
        await task.ConfigureAwait(true);
    }

    private void OnLoadingFailed(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        var key = string.IsNullOrWhiteSpace(requestId) ? null : BrowserRecordingCdp.NetworkKey(sessionId, requestId);
        if (key is null || !_network.TryGetValue(key, out var capture))
        {
            return;
        }

        capture.LoadingError = GetString(root, "errorText") ?? capture.LoadingError;
        PersistNetwork(capture, responseBody: null, base64: false, error: capture.LoadingError);
    }

    private void OnConsole(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        var message = doc.RootElement.TryGetProperty("args", out var args) ? args.ToString() : json;
        Append(new BrowserRecordingStep(
            NextSeq(), NowMs(), "console", GetString(doc.RootElement, "type") ?? "log",
            _webView.Source, _webView.DocumentTitle, null, null, message, null, null, null, null, null, null,
            string.IsNullOrEmpty(sessionId) ? null : _webView.Source));
    }

    private void OnException(string json, string sessionId)
    {
        Append(new BrowserRecordingStep(
            NextSeq(), NowMs(), "console", "exception",
            _webView.Source, _webView.DocumentTitle, null, null, json, null, null, null, null, null, null,
            string.IsNullOrEmpty(sessionId) ? null : _webView.Source));
    }

    private async Task FetchBodyAndPersistAsync(NetworkCapture capture)
    {
        string? body = null;
        var base64 = false;
        string? error = null;
        try
        {
            var parameters = JsonSerializer.Serialize(new { requestId = capture.CdpRequestId });
            var responseJson = await CallAsync(capture.SessionId, "Network.getResponseBody", parameters)
                .ConfigureAwait(true);
            using var doc = JsonDocument.Parse(responseJson);
            if (doc.RootElement.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String)
            {
                body = bodyEl.GetString();
            }

            base64 = doc.RootElement.TryGetProperty("base64Encoded", out var b64) && b64.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        PersistNetwork(capture, body, base64, error);
    }

    private void PersistNetwork(NetworkCapture capture, string? responseBody, bool base64, string? error)
    {
        var summary = new BrowserNetworkEntrySummary(
            capture.RequestId,
            capture.Method,
            capture.Url,
            capture.Status,
            capture.ResourceType,
            capture.MimeType,
            capture.TimestampMs,
            !string.IsNullOrEmpty(capture.RequestBody),
            !string.IsNullOrEmpty(responseBody),
            capture.ResponseBodyBytes,
            capture.LoadingError ?? error);

        var detail = new BrowserNetworkEntryDetail(
            summary,
            capture.RequestHeaders,
            capture.RequestBody,
            capture.ResponseHeaders,
            responseBody,
            base64,
            error);

        _store.WriteNetworkDetail(_sessionId, _recordingId, detail);
        Append(new BrowserRecordingStep(
            NextSeq(),
            capture.TimestampMs,
            "network",
            capture.Method,
            capture.Url,
            null, null, null, null, null, null,
            capture.RequestId,
            capture.Method,
            capture.Status,
            capture.ResourceType,
            capture.FrameUrl));
    }

    private void Append(BrowserRecordingStep step) =>
        _store.AppendStep(_sessionId, _recordingId, step);

    private async Task SetRecorderEnabledAsync(bool enabled)
    {
        _recorderEnabled = enabled;
        try
        {
            if (!string.IsNullOrWhiteSpace(_recordScript))
            {
                await _webView.ExecuteScriptAsync(_recordScript).ConfigureAwait(true);
            }

            await _webView.ExecuteScriptAsync(
                    "window.__athlonRecord && window.__athlonRecord.setEnabled(" + (enabled ? "true" : "false") + ")")
                .ConfigureAwait(true);
        }
        catch
        {
            // Document may be navigating.
        }

        foreach (var frame in _frames.ToArray())
        {
            await EnableFrameRecorderAsync(frame).ConfigureAwait(true);
        }
    }

    private void Subscribe(string eventName, Action<string, string> ingest)
    {
        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> handler = (_, args) =>
        {
            try
            {
                ingest(args.ParameterObjectAsJson, args.SessionId ?? string.Empty);
            }
            catch
            {
                // Ignore malformed CDP payloads.
            }
        };
        _webView.GetDevToolsProtocolEventReceiver(eventName).DevToolsProtocolEventReceived += handler;
        _subscriptions.Add((eventName, handler));
    }

    private Task<string> CallAsync(string? sessionId, string method, string parameters) =>
        string.IsNullOrEmpty(sessionId)
            ? _webView.CallDevToolsProtocolMethodAsync(method, parameters)
            : _webView.CallDevToolsProtocolMethodForSessionAsync(sessionId, method, parameters);

    private HashSet<string> FrameIdSet() => new(_oopifFrameIds.Keys, StringComparer.Ordinal);

    private static IEnumerable<string> ReadFrameTreeIds(string treeJson)
    {
        using var doc = JsonDocument.Parse(treeJson);
        if (!doc.RootElement.TryGetProperty("frameTree", out var tree))
        {
            yield break;
        }

        foreach (var id in WalkFrameIds(tree))
        {
            yield return id;
        }
    }

    private static IEnumerable<string> WalkFrameIds(JsonElement tree)
    {
        if (tree.TryGetProperty("frame", out var frame)
            && frame.TryGetProperty("id", out var idEl)
            && idEl.ValueKind == JsonValueKind.String
            && idEl.GetString() is { Length: > 0 } id)
        {
            yield return id;
        }

        if (!tree.TryGetProperty("childFrames", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var child in children.EnumerateArray())
        {
            foreach (var nested in WalkFrameIds(child))
            {
                yield return nested;
            }
        }
    }

    private long NextSeq() => Interlocked.Increment(ref _seq);

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static Dictionary<string, string> ParseHeaders(JsonElement parent, string propertyName)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!parent.TryGetProperty(propertyName, out var headers) || headers.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in headers.EnumerateObject())
        {
            result[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                ? prop.Value.GetString() ?? string.Empty
                : prop.Value.ToString();
        }

        return result;
    }

    private sealed class NetworkCapture
    {
        public required string RequestId { get; init; }
        public required string CdpRequestId { get; init; }
        public string SessionId { get; init; } = "";
        public string Method { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public int? Status { get; set; }
        public string? ResourceType { get; set; }
        public string? MimeType { get; set; }
        public string? FrameUrl { get; set; }
        public long TimestampMs { get; set; }
        public string? RequestBody { get; set; }
        public Dictionary<string, string> RequestHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ResponseHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int? ResponseBodyBytes { get; set; }
        public string? LoadingError { get; set; }
    }
}
