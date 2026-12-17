using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Core.Streaming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Controls;

/// <summary>WebView2 startup, navigation and page messages.</summary>
public partial class WebChatView
{
    private async Task EnsureReadyAsync()
    {
        if (_initialized)
        {
            return;
        }

        if (_initTask is { IsFaulted: true } or { IsCanceled: true })
        {
            _initTask = null;
        }

        _initTask ??= InitializeWebViewAsync();
        await _initTask.ConfigureAwait(true);
    }

    private async Task InitializeWebViewAsync()
    {
        if (_initialized)
        {
            return;
        }

        try
        {
            // Wait until the host has a real size. Creating WebView2 at 0×0 (or while the
            // parent is still settling into Maximized) leaves a dead HWND — blank sidebar/chat.
            for (var i = 0; i < 8 && (ActualWidth < 1 || ActualHeight < 1); i++)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            }

            if (ActualWidth < 1 || ActualHeight < 1)
            {
                App.StartupTrace(
                    $"WebChatView deferring init until sized (w={ActualWidth:0.##} h={ActualHeight:0.##})");
                // SizeChanged / IsVisibleChanged will retry via EnsureReadyAsync once layout settles.
                _initTask = null;
                return;
            }

            await WebView2Initializer.EnsureCoreWebView2Async(ChatWebView).ConfigureAwait(true);
            ChatWebView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            ChatWebView.CoreWebView2.Settings.IsScriptEnabled = true;
            ChatWebView.CoreWebView2.Settings.IsWebMessageEnabled = true;
            ChatWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            // Shell is an app surface, not a browser page — F5 / Ctrl+R would wipe React state.
            ChatWebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
            ChatWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            ChatWebView.CoreWebView2.NavigationStarting += OnNavigationStarting;
            ChatWebView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            var assetsDir = ChatMarkdownAssets.AssetsDirectory;
            if (Directory.Exists(assetsDir))
            {
                ChatWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    ChatMarkdownAssets.VirtualHost,
                    assetsDir,
                    CoreWebView2HostResourceAccessKind.Allow);
            }

            // The bundled Mermaid runtime lives in its own folder (shared with the preview
            // window) and gets its own host so the timeline can lazy-load it on demand.
            var mermaidDir = ChatMarkdownAssets.MermaidAssetsDirectory;
            if (Directory.Exists(mermaidDir))
            {
                ChatWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    ChatMarkdownAssets.MermaidVirtualHost,
                    mermaidDir,
                    CoreWebView2HostResourceAccessKind.Allow);
            }

            ApplyThemeBackground();
            await NavigateShellAsync().ConfigureAwait(true);
            _initialized = true;
            ShellReady?.Invoke(this, EventArgs.Empty);
            App.StartupTrace("WebChatView initialization completed");
        }
        catch (Exception ex)
        {
            _initTask = null;
            App.StartupTrace($"WebChatView initialization failed: {ex}");
            ReportInitializationFailure(Strings.Format("Chat_RenderInitFailed", ex.Message));
            throw;
        }
    }

    private void ReportInitializationFailure(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ReportInitializationFailure(message));
            return;
        }

        InitializationFailed?.Invoke(this, message);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            JsonDocument? document = null;
            try
            {
                document = JsonDocument.Parse(e.WebMessageAsJson ?? "{}");
                var root = document.RootElement;
                // Some WebView2 hosts deliver a JSON string payload; unwrap once.
                if (root.ValueKind == JsonValueKind.String)
                {
                    var inner = root.GetString();
                    if (!string.IsNullOrWhiteSpace(inner))
                    {
                        try
                        {
                            document.Dispose();
                            document = JsonDocument.Parse(inner);
                            root = document.RootElement;
                        }
                        catch (JsonException)
                        {
                            return;
                        }
                    }
                }

                if (!root.TryGetProperty("type", out var typeEl))
                {
                    return;
                }

                var type = typeEl.GetString();
                if (string.IsNullOrWhiteSpace(type))
                {
                    return;
                }

                DispatchPageMessage(type, root, e);
            }
            catch (JsonException)
            {
            }
            finally
            {
                document?.Dispose();
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"WebChatView copy message failed: {ex.Message}");
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsChatShellNavigation(e.Uri))
        {
            return;
        }

        e.Cancel = true;
        if (IsBlockedBlankNavigation(e.Uri))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(e.Uri)
            && e.Uri.StartsWith("athlon://team-trace", StringComparison.OrdinalIgnoreCase))
        {
            InvokeTeamTraceLink(e.Uri);
            return;
        }

        RequestOpenExternalLink(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(e.Uri)
            && e.Uri.StartsWith("athlon://team-trace", StringComparison.OrdinalIgnoreCase))
        {
            InvokeTeamTraceLink(e.Uri);
            return;
        }

        RequestOpenExternalLink(e.Uri);
    }

    private void InvokeTeamTraceLink(string uri)
    {
        if (Dispatcher.CheckAccess())
        {
            TeamTraceLinkRequested?.Invoke(this, uri);
            return;
        }

        Dispatcher.BeginInvoke(() => TeamTraceLinkRequested?.Invoke(this, uri));
    }

    private void RequestOpenExternalLink(string? uri)
    {
        if (!TryGetHttpUrl(uri, out var httpUrl))
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            ExternalLinkRequested?.Invoke(this, httpUrl);
            return;
        }

        Dispatcher.BeginInvoke(() => ExternalLinkRequested?.Invoke(this, httpUrl));
    }

    private static bool IsBlockedBlankNavigation(string? uri) =>
        !string.IsNullOrWhiteSpace(uri)
        && uri.StartsWith("about:blank#blocked", StringComparison.OrdinalIgnoreCase);

    private static bool IsChatShellNavigation(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return true;
        }

        // Chromium maps failed/blocked custom-scheme navigations to about:blank#blocked.
        // Treating that as shell lets the main chat WebView navigate away and paint black.
        if (IsBlockedBlankNavigation(uri))
        {
            return false;
        }

        if (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Temp-file shell HTML (Navigate via file:// — NavigateToString blacks out under custom chrome).
        if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && uri.Contains("athlon-shell-", StringComparison.OrdinalIgnoreCase)
            && uri.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return uri.StartsWith(ChatMarkdownAssets.VirtualBaseUrl, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetHttpUrl(string? uri, out string httpUrl)
    {
        httpUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var absolute))
        {
            return false;
        }

        if (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        httpUrl = absolute.AbsoluteUri;
        return true;
    }

    private void ApplyThemeBackground()
    {
        var chatBg = AppThemeManager.Current.Chrome.ChatBackgroundTop;
        ChatWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(
            chatBg.A,
            chatBg.R,
            chatBg.G,
            chatBg.B);
        Background = new SolidColorBrush(chatBg);
    }

    private async Task ExecuteScriptWhenReadyAsync(string script)
    {
        var expectedGeneration = Volatile.Read(ref _renderGeneration);
        try
        {
            await EnsureReadyAsync().ConfigureAwait(true);
            var documentReady = await WaitForDocumentReadyAsync().ConfigureAwait(true);
            if (!documentReady)
            {
                App.StartupTrace(
                    $"WebChatView ExecuteScript skipped: document not ready ({script.Length} chars)");
                return;
            }

            // Workspace hosts skip the timeline render barrier so theme/i18n scripts are not stalled.
            if (EnableTimeline)
            {
                if (expectedGeneration != Volatile.Read(ref _renderGeneration)
                    || !await WaitForRenderGenerationAsync(expectedGeneration).ConfigureAwait(true)
                    || expectedGeneration != Volatile.Read(ref _renderGeneration))
                {
                    return;
                }

                await _renderOperationGate.WaitAsync().ConfigureAwait(true);
                try
                {
                    if (expectedGeneration != Volatile.Read(ref _renderGeneration))
                    {
                        return;
                    }

                    await ChatWebView.CoreWebView2.ExecuteScriptAsync(script).ConfigureAwait(true);
                }
                finally
                {
                    _renderOperationGate.Release();
                }

                return;
            }

            await ChatWebView.CoreWebView2.ExecuteScriptAsync(script).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            var message = $"WebChatView ExecuteScript failed ({script.Length} chars): {ex.Message}";
            ScriptExecutionFailed?.Invoke(this, message);
            App.StartupTrace(message);
        }
    }

    private async Task<bool> WaitForDocumentReadyAsync()
    {
        if (_documentReady)
        {
            return true;
        }

        var generation = _navigationGeneration;
        var deadline = Task.Delay(TimeSpan.FromSeconds(5));
        var readyTask = _documentReadyTcs.Task;
        var completed = await Task.WhenAny(readyTask, deadline).ConfigureAwait(true);
        if (!ReferenceEquals(completed, readyTask))
        {
            const string timeoutMessage = "WebChatView WaitForDocumentReady timed out after 5s";
            ScriptExecutionFailed?.Invoke(this, timeoutMessage);
            App.StartupTrace(timeoutMessage);
            return false;
        }

        // Only trust the result if the navigation generation hasn't advanced (a newer
        // navigation may have reset the TCS and this completion belongs to a stale one).
        if (generation != _navigationGeneration)
        {
            return false;
        }

        return _documentReady && _documentReadyTcs.Task.IsCompletedSuccessfully;
    }

    private async Task NavigateShellAsync()
    {
        var generation = ++_navigationGeneration;
        _documentReady = false;
        // Reset the completion source so WaitForDocumentReadyAsync awaits this navigation.
        _documentReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            ChatWebView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            if (generation == _navigationGeneration)
            {
                _documentReady = e.IsSuccess;
                if (!e.IsSuccess)
                {
                    App.StartupTrace($"WebChatView navigation failed: {e.WebErrorStatus}");
                }
            }

            _documentReadyTcs.TrySetResult(e.IsSuccess);
        }

        try
        {
            ChatWebView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;

            // NavigateToString + WindowStyle=None often blacks out WebView2 (same lesson as TeamTrace).
            // Load via a temp file URI so Chromium composites the React shell reliably.
            var html = _htmlBuilder.BuildShellHtml(
                ResolveSsoDisplayName(),
                TtsController?.Enabled ?? false,
                atomicReplay: ResolveAtomicReplayEnabled(),
                viewMode: ShellViewMode);
            TryDeleteShellTempHtml();
            _shellTempHtmlPath = Path.Combine(
                Path.GetTempPath(),
                $"athlon-shell-{ShellViewMode}-{Guid.NewGuid():N}.html");
            await File.WriteAllTextAsync(_shellTempHtmlPath, html, Encoding.UTF8).ConfigureAwait(true);
            var navUri = new Uri(_shellTempHtmlPath).AbsoluteUri;
            ChatWebView.CoreWebView2.Navigate(navUri);

            var success = await _documentReadyTcs.Task.ConfigureAwait(true);
            if (!success || generation != _navigationGeneration)
            {
                throw new InvalidOperationException("WebChatView shell navigation failed.");
            }
        }
        catch (Exception ex)
        {
            ChatWebView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            App.StartupTrace($"WebChatView shell navigation failed: {ex}");
            throw;
        }

        // Re-attach read-aloud after every navigation: the previous page (and its post target) is gone.
        // The enabled flag was already baked into the shell by the line above, so no script push is
        // needed here.
        //
        // Deliberately NOT awaiting PushTtsConfigAsync(): it goes through ExecuteScriptWhenReadyAsync,
        // which awaits EnsureReadyAsync(), which awaits _initTask -- and _initTask is the very
        // InitializeWebViewAsync call that is executing this method. _initialized only flips true
        // after this method returns, so awaiting it here deadlocks the UI thread and every later
        // render/replay (including session switches) blocks forever behind it.
        AttachTtsTransport();
    }

    private async Task DispatchRpcRequestAsync(
        string id,
        string method,
        JsonElement? parameters,
        IReadOnlyList<object>? additionalObjects)
    {
        try
        {
            var responseJson = await _bridge.DispatchAsync(id, method, parameters, additionalObjects).ConfigureAwait(true);
            await PostToPageAsync(responseJson).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await PostToPageAsync(WebBridgeDispatcher.SerializeRpcError(id, ex.Message)).ConfigureAwait(true);
        }
    }
}
