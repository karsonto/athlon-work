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
    private readonly List<(string EventName, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> Handler)> _subscriptions = [];
    private readonly ConcurrentBag<Task> _pendingBodies = [];
    private long _seq;
    private bool _disposed;
    private string? _documentScriptId;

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

        await _webView.CallDevToolsProtocolMethodAsync("Network.enable", "{}").ConfigureAwait(true);
        Subscribe("Network.requestWillBeSent", OnRequestWillBeSent);
        Subscribe("Network.responseReceived", OnResponseReceived);
        Subscribe("Network.loadingFinished", json => _ = OnLoadingFinishedAsync(json));
        Subscribe("Network.loadingFailed", OnLoadingFailed);
        Subscribe("Runtime.consoleAPICalled", OnConsole);
        Subscribe("Runtime.exceptionThrown", OnException);

        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.NavigationCompleted += OnNavigationCompleted;

        var script = BrowserAutomationHost.TryLoadRecordHostScript();
        if (string.IsNullOrWhiteSpace(script))
        {
            throw new InvalidOperationException("Browser recording script is missing.");
        }

        _documentScriptId = await _webView.AddScriptToExecuteOnDocumentCreatedAsync(script).ConfigureAwait(true);
        await _webView.ExecuteScriptAsync(script).ConfigureAwait(true);
        await SetRecorderEnabledAsync(true).ConfigureAwait(true);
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
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var json = e.TryGetWebMessageAsString();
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

            Append(new BrowserRecordingStep(
                NextSeq(),
                root.TryGetProperty("t", out var tEl) && tEl.TryGetInt64(out var t) ? t : NowMs(),
                GetString(root, "kind") ?? "action",
                GetString(root, "action"),
                GetString(root, "url"),
                GetString(root, "title"),
                GetString(root, "role"),
                GetString(root, "name"),
                GetString(root, "text"),
                GetString(root, "selector"),
                GetString(root, "value"),
                null, null, null, null));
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
        _ = SetRecorderEnabledAsync(true);
    }

    private void OnRequestWillBeSent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var capture = _network.GetOrAdd(requestId, id => new NetworkCapture { RequestId = id });
        capture.ResourceType = GetString(root, "type") ?? capture.ResourceType;
        capture.TimestampMs = NowMs();
        if (root.TryGetProperty("request", out var request))
        {
            capture.Method = GetString(request, "method") ?? capture.Method;
            capture.Url = GetString(request, "url") ?? capture.Url;
            capture.RequestBody = GetString(request, "postData") ?? capture.RequestBody;
            capture.RequestHeaders = ParseHeaders(request, "headers");
        }
    }

    private void OnResponseReceived(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        if (string.IsNullOrWhiteSpace(requestId) || !_network.TryGetValue(requestId, out var capture))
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

    private async Task OnLoadingFinishedAsync(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        if (string.IsNullOrWhiteSpace(requestId) || !_network.TryGetValue(requestId, out var capture))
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

    private void OnLoadingFailed(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var requestId = GetString(root, "requestId");
        if (string.IsNullOrWhiteSpace(requestId) || !_network.TryGetValue(requestId, out var capture))
        {
            return;
        }

        capture.LoadingError = GetString(root, "errorText") ?? capture.LoadingError;
        PersistNetwork(capture, responseBody: null, base64: false, error: capture.LoadingError);
    }

    private void OnConsole(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var message = doc.RootElement.TryGetProperty("args", out var args) ? args.ToString() : json;
        Append(new BrowserRecordingStep(
            NextSeq(), NowMs(), "console", GetString(doc.RootElement, "type") ?? "log",
            _webView.Source, _webView.DocumentTitle, null, null, message, null, null, null, null, null, null));
    }

    private void OnException(string json)
    {
        Append(new BrowserRecordingStep(
            NextSeq(), NowMs(), "console", "exception",
            _webView.Source, _webView.DocumentTitle, null, null, json, null, null, null, null, null, null));
    }

    private async Task FetchBodyAndPersistAsync(NetworkCapture capture)
    {
        string? body = null;
        var base64 = false;
        string? error = null;
        try
        {
            var parameters = JsonSerializer.Serialize(new { requestId = capture.RequestId });
            var responseJson = await _webView.CallDevToolsProtocolMethodAsync("Network.getResponseBody", parameters)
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
            capture.ResourceType));
    }

    private void Append(BrowserRecordingStep step) =>
        _store.AppendStep(_sessionId, _recordingId, step);

    private async Task SetRecorderEnabledAsync(bool enabled)
    {
        try
        {
            var script = BrowserAutomationHost.TryLoadRecordHostScript();
            if (!string.IsNullOrWhiteSpace(script))
            {
                await _webView.ExecuteScriptAsync(script).ConfigureAwait(true);
            }

            await _webView.ExecuteScriptAsync(
                    "window.__athlonRecord && window.__athlonRecord.setEnabled(" + (enabled ? "true" : "false") + ")")
                .ConfigureAwait(true);
        }
        catch
        {
            // Document may be navigating.
        }
    }

    private void Subscribe(string eventName, Action<string> ingest)
    {
        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> handler = (_, args) =>
        {
            try
            {
                ingest(args.ParameterObjectAsJson);
            }
            catch
            {
                // Ignore malformed CDP payloads.
            }
        };
        _webView.GetDevToolsProtocolEventReceiver(eventName).DevToolsProtocolEventReceived += handler;
        _subscriptions.Add((eventName, handler));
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
        public string Method { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public int? Status { get; set; }
        public string? ResourceType { get; set; }
        public string? MimeType { get; set; }
        public long TimestampMs { get; set; }
        public string? RequestBody { get; set; }
        public Dictionary<string, string> RequestHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ResponseHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int? ResponseBodyBytes { get; set; }
        public string? LoadingError { get; set; }
    }
}
