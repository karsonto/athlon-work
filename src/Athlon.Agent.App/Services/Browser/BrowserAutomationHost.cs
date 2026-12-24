using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.Core;
using Athlon.Agent.App.Services.ComputerUse;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Browser;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Browser;

public sealed class BrowserAutomationHost : IBrowserAutomationHost
{
    internal const string AriaHostEmbeddedResourceName =
        "Athlon.Agent.App.Assets.Browser.athlon-aria-host.js";

    internal const string RecordHostEmbeddedResourceName =
        "Athlon.Agent.App.Assets.Browser.athlon-record-host.js";

    private readonly WorkspacePaneViewModel _pane;
    private readonly BrowserWebViewRegistry _registry;
    private readonly BrowserDevToolsRegistry _devToolsRegistry;
    private readonly IAgentRunContextAccessor _runContext;
    private readonly IImageAttachmentStore _images;
    private readonly IImageAttachmentPruner _pruner;
    private readonly BrowserRecordingFileStore _recordings;
    private readonly AsyncLocal<string?> _tabScope = new();

    public BrowserAutomationHost(
        WorkspacePaneViewModel pane,
        BrowserWebViewRegistry registry,
        BrowserDevToolsRegistry devToolsRegistry,
        IAgentRunContextAccessor runContext,
        IImageAttachmentStore images,
        IImageAttachmentPruner pruner,
        BrowserRecordingFileStore recordings)
    {
        _pane = pane;
        _registry = registry;
        _devToolsRegistry = devToolsRegistry;
        _runContext = runContext;
        _images = images;
        _pruner = pruner;
        _recordings = recordings;
    }

    public IDisposable UseTab(string? tabId)
    {
        var previous = _tabScope.Value;
        _tabScope.Value = string.IsNullOrWhiteSpace(tabId) ? null : tabId.Trim();
        return new TabScope(this, previous);
    }

    public Task<IReadOnlyList<BrowserTabSnapshot>> ListTabsAsync(CancellationToken cancellationToken = default) =>
        RunOnUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessionId = ResolveRunSessionId();
            EnsureBrowserSessionIsDisplayed(sessionId);
            var bag = _pane.GetOrCreateBag(sessionId);
            var activeId = bag.ActiveTab is BrowserWorkspaceTabViewModel active ? active.Id : Guid.Empty;
            IReadOnlyList<BrowserTabSnapshot> tabs = bag.Tabs
                .OfType<BrowserWorkspaceTabViewModel>()
                .Select(tab => SnapshotTab(tab, tab.Id == activeId))
                .ToArray();
            return Task.FromResult(tabs);
        }, cancellationToken);

    public Task<BrowserTabSnapshot> CreateTabAsync(string? url = null, CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessionId = ResolveRunSessionId();
            EnsureBrowserSessionIsDisplayed(sessionId);
            BrowserWorkspaceTabViewModel tab;
            if (string.IsNullOrWhiteSpace(url))
            {
                tab = _pane.AddBrowserTab(sessionId, activateInUi: true);
            }
            else
            {
                tab = _pane.OpenUrlInBrowserTab(url, sessionId, activateInUi: true);
                var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
                var normalized = BrowserWorkspaceTabViewModel.NormalizeUrl(url);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    await BrowserDocumentLoad.NavigateAsync(webView, normalized, cancellationToken)
                        .ConfigureAwait(true);
                }
            }

            return SnapshotTab(tab, isActive: true);
        }, cancellationToken);

    public Task<BrowserTabSnapshot> SelectTabAsync(string tabId, CancellationToken cancellationToken = default) =>
        RunOnUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = ResolveRequiredTab(tabId);
            if (!ReferenceEquals(_pane.ActiveTab, tab))
            {
                _pane.ActiveTab = tab;
            }

            return Task.FromResult(SnapshotTab(tab, isActive: true));
        }, cancellationToken);

    public Task EnsureBrowserTabAsync(CancellationToken cancellationToken = default) =>
        RunOnUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = EnsureBrowserTabCore();
            return Task.CompletedTask;
        }, cancellationToken);

    public Task NavigateAsync(
        BrowserNavigateAction action,
        string? url = null,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            tab.IsLoading = true;
            try
            {
                switch (action)
                {
                    case BrowserNavigateAction.Back:
                        if (webView.CanGoBack)
                        {
                            webView.GoBack();
                            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
                        }
                        else
                        {
                            tab.IsLoading = false;
                        }
                        break;
                    case BrowserNavigateAction.Forward:
                        if (webView.CanGoForward)
                        {
                            webView.GoForward();
                            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
                        }
                        else
                        {
                            tab.IsLoading = false;
                        }
                        break;
                    case BrowserNavigateAction.Reload:
                        await BrowserDocumentLoad.ReloadAsync(webView, cancellationToken).ConfigureAwait(true);
                        break;
                    default:
                    {
                        var normalized = BrowserWorkspaceTabViewModel.NormalizeUrl(url);
                        if (string.IsNullOrWhiteSpace(normalized))
                        {
                            throw new InvalidOperationException("A valid http(s) or file:// URL is required.");
                        }

                        tab.AddressText = normalized;
                        tab.CurrentUrl = normalized;
                        await BrowserDocumentLoad.NavigateAsync(webView, normalized, cancellationToken)
                            .ConfigureAwait(true);
                        break;
                    }
                }
            }
            catch
            {
                tab.IsLoading = false;
                throw;
            }
        }, cancellationToken);

    public Task<BrowserPageInfo> GetPageInfoAsync(CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            return new BrowserPageInfo(
                webView.Source ?? tab.CurrentUrl ?? string.Empty,
                webView.DocumentTitle ?? tab.Title ?? string.Empty,
                tab.Id.ToString("D"));
        }, cancellationToken);

    public async Task<BrowserScreenshotCapture?> CaptureScreenshotAsync(
        bool fullPage = false,
        CancellationToken cancellationToken = default)
    {
        var sessionId = _runContext.Current?.SessionId;
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        var captured = await RunOnUiAsync(
            () => ReadPngAsync(fullPage, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (captured is null)
        {
            return null;
        }

        var attachment = _images.SaveBrowserFrame(sessionId, captured.Value.MimeType, captured.Value.Bytes);
        await _pruner.PruneAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return new BrowserScreenshotCapture(
            attachment,
            captured.Value.Url,
            captured.Value.Title,
            captured.Value.FullPage,
            captured.Value.Clipped);
    }

    public Task<string> ExecuteAriaAsync(
        string operation,
        string? argsJson = null,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(operation))
            {
                throw new ArgumentException("ARIA operation is required.", nameof(operation));
            }

            // Activate the Browser tab so BrowserViewsHost shows the live WebView2.
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            // A file navigation can still be committing. Reading before NavigationCompleted
            // walks the previous document while the control is about to paint the new one.
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            await EnsureAriaHostInjectedAsync(webView).ConfigureAwait(true);

            var argsLiteral = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson.Trim();
            using (JsonDocument.Parse(argsLiteral))
            {
            }

            var opLiteral = JsonSerializer.Serialize(operation);
            var script =
                "(async function(){" +
                "const host=window.__athlonAria;" +
                "if(!host||typeof host.invoke!=='function'){" +
                "return JSON.stringify({ok:false,error:'ARIA host script is not loaded'});}" +
                "try{" +
                $"const result=await host.invoke({opLiteral},{argsLiteral});" +
                "return JSON.stringify(result);" +
                "}catch(e){return JSON.stringify({ok:false,error:String(e&&e.message||e)});} " +
                "})()";

            // Run in the document currently painted. CDP Runtime.evaluate stays on a
            // previous file:// execution context after Runtime.enable, so it can return
            // the cached document while the WebView is already showing the new file.
            var raw = await EvaluateScriptAwaitingPromiseAsync(webView, script, cancellationToken)
                .ConfigureAwait(true);
            return UnwrapExecuteScriptJson(raw);
        }, cancellationToken);

    public Task<BrowserNetworkListResult> ListNetworkEntriesAsync(
        int limit,
        string? urlContains,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            var session = await ResolveDevToolsSessionAsync(cancellationToken).ConfigureAwait(true);
            return session.ListNetworkEntries(limit, urlContains);
        }, cancellationToken);

    public Task<BrowserNetworkEntryDetail> GetNetworkEntryAsync(
        string requestId,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(requestId))
            {
                throw new ArgumentException("requestId is required.", nameof(requestId));
            }

            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            var session = await ResolveDevToolsSessionAsync(cancellationToken).ConfigureAwait(true);
            return await session.GetNetworkEntryAsync(requestId.Trim(), cancellationToken).ConfigureAwait(true);
        }, cancellationToken);

    public Task<BrowserConsoleReadResult> ReadConsoleAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            var session = await ResolveDevToolsSessionAsync(cancellationToken).ConfigureAwait(true);
            return session.ReadConsoleEntries(limit);
        }, cancellationToken);

    public Task<IReadOnlyList<BrowserCookieEntry>> GetCookiesAsync(
        string? url,
        CancellationToken cancellationToken = default) =>
        RunOnUiAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = EnsureBrowserTabCore();
            var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
            await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);
            var target = ResolveCookieUrl(url, tab, webView);
            var cookies = await webView.CookieManager.GetCookiesAsync(target).ConfigureAwait(true);
            var entries = new List<BrowserCookieEntry>(cookies.Count);
            foreach (var cookie in cookies)
            {
                // .NET wrapper: Expires is a DateTime; DateTime.MinValue marks a session cookie.
                var isSession = cookie.Expires == DateTime.MinValue;
                entries.Add(new BrowserCookieEntry(
                    cookie.Name ?? string.Empty,
                    cookie.Value ?? string.Empty,
                    cookie.Domain,
                    cookie.Path,
                    isSession,
                    isSession
                        ? null
                        : DateTime.SpecifyKind(cookie.Expires, DateTimeKind.Utc)
                            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                    cookie.IsHttpOnly,
                    cookie.IsSecure,
                    cookie.SameSite.ToString()));
            }

            return (IReadOnlyList<BrowserCookieEntry>)entries;
        }, cancellationToken);

    public Task<IReadOnlyList<BrowserRecordingSummary>> ListRecordingsAsync(
        CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _recordings.List(ResolveRunSessionId());
        }, cancellationToken);

    public Task<BrowserRecordingReadResult> ReadRecordingAsync(
        string recordingId,
        int offset,
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(recordingId))
            {
                throw new ArgumentException("recordingId is required.", nameof(recordingId));
            }

            return _recordings.Read(ResolveRunSessionId(), recordingId.Trim(), offset, limit);
        }, cancellationToken);

    public Task<BrowserRecordingNetworkDetail> GetRecordingNetworkAsync(
        string recordingId,
        string requestId,
        CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(recordingId) || string.IsNullOrWhiteSpace(requestId))
            {
                throw new ArgumentException("recordingId and requestId are required.");
            }

            return _recordings.GetNetwork(ResolveRunSessionId(), recordingId.Trim(), requestId.Trim());
        }, cancellationToken);

    private static string ResolveCookieUrl(string? url, BrowserWorkspaceTabViewModel tab, CoreWebView2 webView)
    {
        var candidate = url;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            // CoreWebView2.Source is a plain string (unlike a Uri).
            candidate = string.IsNullOrEmpty(webView.Source) ? tab.CurrentUrl : webView.Source;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            throw new InvalidOperationException(
                "No URL available to read cookies for. Pass url or navigate to a page first.");
        }

        candidate = candidate.Trim();
        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"A valid http(s) URL is required to read cookies (got: {url}).");
        }

        return uri.AbsoluteUri;
    }

    private BrowserWorkspaceTabViewModel EnsureBrowserTabCore()
    {
        var sessionId = ResolveRunSessionId();
        EnsureBrowserSessionIsDisplayed(sessionId);

        var existing = ResolveTargetTab(sessionId);
        if (existing is not null)
        {
            if (!ReferenceEquals(_pane.ActiveTab, existing))
            {
                _pane.ActiveTab = existing;
            }

            return existing;
        }

        return _pane.AddBrowserTab(sessionId, activateInUi: true);
    }

    private void EnsureBrowserSessionIsDisplayed(string sessionId)
    {
        if (_pane.IsDisplayedSession(sessionId))
        {
            return;
        }

        throw new InvalidOperationException(
            "Browser automation requires the target session to be displayed. " +
            "Switch to that conversation first, then retry the browser tool.");
    }

    private string ResolveRunSessionId()
    {
        var fromRun = _runContext.Current?.SessionId;
        if (!string.IsNullOrWhiteSpace(fromRun))
        {
            return fromRun;
        }

        var displayed = _pane.DisplayedSessionId;
        if (!string.IsNullOrWhiteSpace(displayed))
        {
            return displayed;
        }

        throw new InvalidOperationException("No agent session is available for browser automation.");
    }

    private const int MaxFullPageEdgeCssPx = 16_384;

    private readonly record struct VisiblePng(
        byte[] Bytes,
        string MimeType,
        string Url,
        string Title,
        bool FullPage,
        bool Clipped);

    private async Task<VisiblePng?> ReadPngAsync(bool fullPage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sessionId = ResolveRunSessionId();
        EnsureBrowserSessionIsDisplayed(sessionId);
        var tab = ResolveTargetTab(sessionId);
        if (tab is null)
        {
            return null;
        }

        var activated = !ReferenceEquals(_pane.ActiveTab, tab);
        if (activated)
        {
            _pane.ActiveTab = tab;
        }

        var webView = await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);
        await WaitForScreenshotReadyAsync(tab, webView, activated, cancellationToken).ConfigureAwait(true);
        var captured = fullPage
            ? await CaptureFullPagePngAsync(webView).ConfigureAwait(true)
            : await CaptureVisiblePngAsync(webView).ConfigureAwait(true);
        if (captured.Bytes is not { Length: > 0 })
        {
            return null;
        }

        var shrunk = BrowserScreenshotEncoder.Shrink(captured.Bytes);
        return new VisiblePng(
            shrunk.Bytes,
            shrunk.MimeType,
            webView.Source ?? tab.CurrentUrl ?? string.Empty,
            webView.DocumentTitle ?? tab.Title ?? string.Empty,
            fullPage,
            captured.Clipped);
    }

    /// <summary>
    /// Avoids stale tool-card PNGs: wait for navigation to settle, WPF layout after tab
    /// activation, and at least two animation frames before capturing.
    /// </summary>
    private static async Task WaitForScreenshotReadyAsync(
        BrowserWorkspaceTabViewModel tab,
        CoreWebView2 webView,
        bool tabJustActivated,
        CancellationToken cancellationToken)
    {
        // After BrowserViewsHost shows the tab, give layout/render a chance
        // before CapturePreview / CDP would otherwise snapshot a size-zero surface.
        var layoutPasses = tabJustActivated ? 5 : 2;
        for (var i = 0; i < layoutPasses; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
        }

        await WaitForCurrentDocumentAsync(tab, webView, cancellationToken).ConfigureAwait(true);

        try
        {
            await EvaluateScriptAwaitingPromiseAsync(
                    webView,
                    """
                    (async function () {
                      if (document.readyState === 'loading') {
                        await new Promise(function (resolve) {
                          document.addEventListener('DOMContentLoaded', resolve, { once: true });
                        });
                      }
                      await new Promise(function (resolve) {
                        requestAnimationFrame(function () {
                          requestAnimationFrame(resolve);
                        });
                      });
                      return true;
                    })()
                    """,
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch
        {
            // Best-effort; still attempt the capture.
            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Viewport capture via CDP (not CapturePreviewAsync). Preview bitmaps can lag behind
    /// SPA / navigation updates and show up as stale images on the tool card.
    /// </summary>
    private static async Task<(byte[]? Bytes, bool Clipped)> CaptureVisiblePngAsync(CoreWebView2 webView)
    {
        await webView.CallDevToolsProtocolMethodAsync("Page.enable", "{}").ConfigureAwait(true);
        var request = JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = false
        });
        return await CaptureCdpPngAsync(webView, request, clipped: false).ConfigureAwait(true);
    }

    private static async Task<(byte[]? Bytes, bool Clipped)> CaptureFullPagePngAsync(CoreWebView2 webView)
    {
        await webView.CallDevToolsProtocolMethodAsync("Page.enable", "{}").ConfigureAwait(true);
        var metricsJson = await webView.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}")
            .ConfigureAwait(true);
        using var metrics = JsonDocument.Parse(metricsJson);
        if (!TryGetContentSize(metrics.RootElement, out var width, out var height))
        {
            throw new InvalidOperationException("Page layout metrics did not include a content size.");
        }

        var clipped = width > MaxFullPageEdgeCssPx || height > MaxFullPageEdgeCssPx;
        width = Math.Min(width, MaxFullPageEdgeCssPx);
        height = Math.Min(height, MaxFullPageEdgeCssPx);
        var scale = BrowserScreenshotEncoder.FullPageScale(width, height);
        var request = JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = true,
            clip = new { x = 0, y = 0, width, height, scale }
        });
        return await CaptureCdpPngAsync(webView, request, clipped).ConfigureAwait(true);
    }

    private static async Task<(byte[]? Bytes, bool Clipped)> CaptureCdpPngAsync(
        CoreWebView2 webView,
        string requestJson,
        bool clipped)
    {
        var shotJson = await webView.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", requestJson)
            .ConfigureAwait(true);
        using var shot = JsonDocument.Parse(shotJson);
        var data = shot.RootElement.TryGetProperty("data", out var dataElement)
            ? dataElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(data))
        {
            return (null, clipped);
        }

        return (Convert.FromBase64String(data), clipped);
    }

    private static bool TryGetContentSize(JsonElement metrics, out double width, out double height)
    {
        width = 0;
        height = 0;
        if (!metrics.TryGetProperty("cssContentSize", out var content)
            && !metrics.TryGetProperty("contentSize", out content))
        {
            return false;
        }

        if (!content.TryGetProperty("width", out var widthElement)
            || !content.TryGetProperty("height", out var heightElement)
            || widthElement.ValueKind != JsonValueKind.Number
            || heightElement.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        width = widthElement.GetDouble();
        height = heightElement.GetDouble();
        return width >= 1 && height >= 1;
    }

    private BrowserWorkspaceTabViewModel? ResolveTargetTab() =>
        ResolveTargetTab(ResolveRunSessionId());

    private BrowserWorkspaceTabViewModel? ResolveTargetTab(string sessionId)
    {
        var scoped = _tabScope.Value;
        if (!string.IsNullOrWhiteSpace(scoped))
        {
            return FindTab(sessionId, scoped)
                ?? throw new InvalidOperationException($"Browser tab not found: {scoped}");
        }

        var bag = _pane.GetOrCreateBag(sessionId);
        if (_pane.IsDisplayedSession(sessionId)
            && _pane.ActiveTab is BrowserWorkspaceTabViewModel active
            && bag.Tabs.Contains(active))
        {
            return active;
        }

        if (bag.ActiveTab is BrowserWorkspaceTabViewModel bagActive)
        {
            return bagActive;
        }

        return bag.Tabs.OfType<BrowserWorkspaceTabViewModel>().LastOrDefault();
    }

    private BrowserWorkspaceTabViewModel ResolveRequiredTab(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            throw new ArgumentException("tabId is required.", nameof(tabId));
        }

        var sessionId = ResolveRunSessionId();
        EnsureBrowserSessionIsDisplayed(sessionId);
        return FindTab(sessionId, tabId.Trim())
            ?? throw new InvalidOperationException($"Browser tab not found: {tabId.Trim()}");
    }

    private BrowserWorkspaceTabViewModel? FindTab(string sessionId, string tabId)
    {
        if (!Guid.TryParse(tabId, out var id))
        {
            throw new InvalidOperationException($"Browser tab id is not a valid GUID: {tabId}");
        }

        var bag = _pane.GetOrCreateBag(sessionId);
        return bag.Tabs.OfType<BrowserWorkspaceTabViewModel>().FirstOrDefault(tab => tab.Id == id);
    }

    private static BrowserTabSnapshot SnapshotTab(BrowserWorkspaceTabViewModel tab, bool isActive) =>
        new(
            tab.Id.ToString("D"),
            tab.Title ?? string.Empty,
            tab.CurrentUrl ?? tab.AddressText ?? string.Empty,
            isActive);

    private sealed class TabScope(BrowserAutomationHost host, string? previous) : IDisposable
    {
        public void Dispose() => host._tabScope.Value = previous;
    }

    /// <summary>
    /// Dispatcher hops may drop <see cref="AsyncLocal{T}"/>. Capture the tab scope on the
    /// calling flow and restore it for the UI-thread work.
    /// </summary>
    private Task RunOnUiAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        var scopedTabId = _tabScope.Value;
        return UiDispatcherHelper.RunAsync(() => RunWithCapturedTabScopeAsync(scopedTabId, action), cancellationToken);
    }

    private Task<T> RunOnUiAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var scopedTabId = _tabScope.Value;
        return UiDispatcherHelper.RunAsync(() => RunWithCapturedTabScopeAsync(scopedTabId, action), cancellationToken);
    }

    private async Task RunWithCapturedTabScopeAsync(string? scopedTabId, Func<Task> action)
    {
        using (UseTab(scopedTabId))
        {
            await action().ConfigureAwait(true);
        }
    }

    private async Task<T> RunWithCapturedTabScopeAsync<T>(string? scopedTabId, Func<Task<T>> action)
    {
        using (UseTab(scopedTabId))
        {
            return await action().ConfigureAwait(true);
        }
    }

    private async Task<CoreWebView2> WaitForWebViewAsync(Guid tabId, CancellationToken cancellationToken)
    {
        const int maxAttempts = 50;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_registry.TryGet(tabId, out var webView) && webView is not null)
            {
                return webView;
            }

            await Dispatcher.Yield(DispatcherPriority.Background);
            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }

        throw new InvalidOperationException("Browser WebView2 is not ready yet.");
    }

    private async Task<BrowserDevToolsSession> ResolveDevToolsSessionAsync(CancellationToken cancellationToken)
    {
        var tab = EnsureBrowserTabCore();
        await WaitForWebViewAsync(tab.Id, cancellationToken).ConfigureAwait(true);

        if (_devToolsRegistry.TryGet(tab.Id, out var session) && session is not null)
        {
            return session;
        }

        throw new InvalidOperationException("Browser DevTools session is not ready yet.");
    }

    private static async Task EnsureAriaHostInjectedAsync(CoreWebView2 webView)
    {
        if (await IsAriaHostPresentAsync(webView).ConfigureAwait(true))
        {
            return;
        }

        var script = TryLoadAriaHostScript();
        if (string.IsNullOrWhiteSpace(script))
        {
            throw new InvalidOperationException(
                "ARIA host script is missing from the app package (Assets/Browser/athlon-aria-host.js).");
        }

        try
        {
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(script).ConfigureAwait(true);
        }
        catch
        {
            // May already be registered for this CoreWebView2; continue with immediate inject.
        }

        await webView.ExecuteScriptAsync(script).ConfigureAwait(true);

        if (!await IsAriaHostPresentAsync(webView).ConfigureAwait(true))
        {
            throw new InvalidOperationException(
                "ARIA host script injection failed for the current page.");
        }
    }

    private static async Task<bool> IsAriaHostPresentAsync(CoreWebView2 webView)
    {
        try
        {
            var raw = await webView.ExecuteScriptAsync(
                    "(function(){return !!(window.__athlonAria && window.__athlonAria.__version==='2' && typeof window.__athlonAria.invoke==='function');})()")
                .ConfigureAwait(true);
            return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string UnwrapExecuteScriptJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "null")
        {
            return """{"ok":false,"error":"Empty script result"}""";
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                return doc.RootElement.GetString() ?? """{"ok":false,"error":"Empty script result"}""";
            }

            return raw;
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    /// <summary>
    /// Tools must not read the previous document: wait until navigation commits and the
    /// current page reports that it is no longer loading.
    /// </summary>
    private static async Task WaitForCurrentDocumentAsync(
        BrowserWorkspaceTabViewModel tab,
        CoreWebView2 webView,
        CancellationToken cancellationToken)
    {
        await WaitForLoadingToFinishAsync(tab, cancellationToken).ConfigureAwait(true);

        try
        {
            await EvaluateScriptAwaitingPromiseAsync(
                    webView,
                    """
                    (async function () {
                      if (document.readyState === 'loading') {
                        await new Promise(function (resolve) {
                          document.addEventListener('DOMContentLoaded', resolve, { once: true });
                        });
                      }
                      return document.readyState;
                    })()
                    """,
                    cancellationToken)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // The document may still be usable; loading wait already ran.
        }
    }

    private static async Task WaitForLoadingToFinishAsync(
        BrowserWorkspaceTabViewModel tab,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(BrowserDocumentLoad.NavigationTimeoutSeconds);
        while (tab.IsLoading && DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(50, cancellationToken).ConfigureAwait(true);
        }

        if (tab.IsLoading)
        {
            throw new TimeoutException("Timed out waiting for the Browser page to finish loading.");
        }
    }

    /// <summary>
    /// Runs <paramref name="expression"/> in the top-level document the WebView is painting,
    /// and waits for a returned Promise.
    /// <see cref="CoreWebView2.ExecuteScriptAsync"/> targets that document but serializes a
    /// Promise as "{}". CDP <c>Runtime.evaluate</c> can await the Promise, but after
    /// <c>Runtime.enable</c> it may stay bound to a cached file:// context.
    /// </summary>
    private static async Task<string> EvaluateScriptAwaitingPromiseAsync(
        CoreWebView2 webView,
        string expression,
        CancellationToken cancellationToken)
    {
        var key = "__athlonEval" + Guid.NewGuid().ToString("N");
        var starter =
            "(function(){" +
            $"var key='{key}';" +
            "window[key]=null;" +
            "Promise.resolve().then(function(){return (" + expression + ");}).then(function(value){" +
            "window[key]=(typeof value==='string')?value:(JSON.stringify(value) ?? 'null');" +
            "},function(error){" +
            "window[key]=JSON.stringify({ok:false,error:String(error&&error.message||error)});" +
            "});" +
            "return 0;})()";
        var probe =
            "(function(){" +
            $"var value=window['{key}'];" +
            "if(value==null)return '';" +
            "return value;" +
            "})()";

        try
        {
            await webView.ExecuteScriptAsync(starter).ConfigureAwait(true);
            var deadline = DateTime.UtcNow.AddSeconds(40);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var raw = await webView.ExecuteScriptAsync(probe).ConfigureAwait(true);
                if (TryReadCompletedEval(raw, out var value))
                {
                    return value;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return """{"ok":false,"error":"Timed out waiting for the page script result"}""";
                }

                await Task.Delay(50, cancellationToken).ConfigureAwait(true);
            }
        }
        finally
        {
            try
            {
                await webView.ExecuteScriptAsync(
                        "(function(){try{delete window['" + key + "'];}catch(e){}})()")
                    .ConfigureAwait(true);
            }
            catch
            {
                // The document may have navigated away before cleanup.
            }
        }
    }

    private static bool TryReadCompletedEval(string raw, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || raw is "null" or "\"\"")
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            value = doc.RootElement.GetString() ?? string.Empty;
            return value.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string? TryLoadAriaHostScript() =>
        TryLoadBrowserScript("athlon-aria-host.js", AriaHostEmbeddedResourceName);

    internal static string? TryLoadRecordHostScript() =>
        TryLoadBrowserScript("athlon-record-host.js", RecordHostEmbeddedResourceName);

    private static string? TryLoadBrowserScript(string fileName, string embeddedName)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Browser", fileName);
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        catch
        {
            // Fall through to embedded resource.
        }

        try
        {
            var assembly = typeof(BrowserAutomationHost).Assembly;
            using var stream = assembly.GetManifestResourceStream(embeddedName);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }
}
