using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Terminal.Pty;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure.Ssh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Controls;

public partial class TerminalWorkspaceView : UserControl
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private TerminalWorkspaceTabViewModel? _tab;
    private TerminalSessionRegistry? _registry;
    private bool _webviewReady;
    private bool _pageReady;
    private bool _starting;
    private bool _uiCaughtUp;
    private short _cols = 120;
    private short _rows = 30;
    private Action<string>? _outputHandler;

    public TerminalWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Bound once by the persistent host; does not tear down ConPTY on hide.</summary>
    public void BindTab(TerminalWorkspaceTabViewModel tab)
    {
        if (ReferenceEquals(_tab, tab))
        {
            return;
        }

        DetachOutputHandler();
        _tab = tab;
        _ = EnsureInitializedAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged += OnAppThemeChanged;
        _registry ??= TryResolveRegistry();
        if (_tab is null && DataContext is TerminalWorkspaceTabViewModel fromContext)
        {
            _tab = fromContext;
        }

        _ = EnsureInitializedAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        // Do not dispose ConPTY here — persistent host keeps the view alive for off-screen tools.
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is TerminalWorkspaceTabViewModel tab)
        {
            BindTab(tab);
        }
    }

    private void OnAppThemeChanged(object? sender, EventArgs e) => PostTheme();

    private async void RestartButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_tab is null || _tab.IsDisposed)
        {
            return;
        }

        try
        {
            ShowError(null);
            if (_tab.IsRemote)
            {
                await RestartRemoteAsync().ConfigureAwait(true);
            }
            else
            {
                RestartLocalSession();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            App.StartupTrace($"Terminal restart failed: {ex.Message}");
        }
    }

    private async Task RestartRemoteAsync()
    {
        if (_tab is null)
        {
            return;
        }

        var services = (Application.Current as App)?.Services;
        var settings = services?.GetService<AppSettings>();
        var workspace = services?.GetService<IActiveWorkspaceContext>();
        var ssh = services?.GetService<SshWorkspaceConnectionService>();
        if (settings is null || workspace is null || ssh is null)
        {
            ShowError("SSH terminal bridge was not found.");
            return;
        }

        var launch = await WorkspaceTerminalBootstrap.PrepareAsync(settings, workspace, ssh)
            .ConfigureAwait(true);
        DisposeCurrentSession();
        WorkspaceTerminalBootstrap.Apply(_tab, launch);
        ShellLabel.Text = BuildShellCaption(_tab);
        SyncTabTitle(_tab);
        if (!string.IsNullOrWhiteSpace(_tab.StartupError))
        {
            ShowError(_tab.StartupError);
            return;
        }

        StartSessionAndBind(clearUi: true);
    }

    private void RestartLocalSession()
    {
        if (_tab is null)
        {
            return;
        }

        EnsureShellConfigured(_tab);
        DisposeCurrentSession();
        StartSessionAndBind(clearUi: true);
    }

    private async Task EnsureInitializedAsync()
    {
        if (_tab is null || _tab.IsDisposed || _starting)
        {
            return;
        }

        _starting = true;
        try
        {
            EnsureShellConfigured(_tab);
            ShellLabel.Text = BuildShellCaption(_tab);
            SyncTabTitle(_tab);
            if (!string.IsNullOrWhiteSpace(_tab.StartupError))
            {
                ShowError(_tab.StartupError);
                return;
            }

            ShowError(null);
            // Start ConPTY before WebView cold-start so tools + SSH handshake do not wait on xterm.
            EnsureSessionExists();
            await EnsureWebViewAsync().ConfigureAwait(true);
            BindOutputToUi();
            PostTheme();
            PostFocus();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            App.StartupTrace($"Terminal init failed: {ex.Message}");
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task EnsureWebViewAsync()
    {
        if (_webviewReady && TerminalWebView.CoreWebView2 is not null)
        {
            if (!_pageReady)
            {
                await WaitForPageReadyAsync().ConfigureAwait(true);
            }

            return;
        }

        await WebView2Initializer.EnsureCoreWebView2Async(TerminalWebView).ConfigureAwait(true);
        var core = TerminalWebView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsWebMessageEnabled = true;

        var assetsDir = TerminalWebAssets.AssetsDirectory;
        if (Directory.Exists(assetsDir))
        {
            core.SetVirtualHostNameToFolderMapping(
                TerminalWebAssets.VirtualHost,
                assetsDir,
                CoreWebView2HostResourceAccessKind.Allow);
        }

        core.WebMessageReceived -= OnWebMessageReceived;
        core.WebMessageReceived += OnWebMessageReceived;
        _pageReady = false;
        core.Navigate(TerminalWebAssets.IndexUrl);
        _webviewReady = true;
        await WaitForPageReadyAsync().ConfigureAwait(true);
    }

    private async Task WaitForPageReadyAsync()
    {
        for (var i = 0; i < 50 && !_pageReady; i++)
        {
            await Task.Delay(100).ConfigureAwait(true);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var json = e.WebMessageAsJson;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // chrome.webview posts objects; WebMessageAsJson may wrap a string payload.
            if (root.ValueKind == JsonValueKind.String)
            {
                using var inner = JsonDocument.Parse(root.GetString() ?? "{}");
                root = inner.RootElement.Clone();
            }

            var type = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            switch (type)
            {
                case "ready":
                    _pageReady = true;
                    if (root.TryGetProperty("cols", out var cols) && cols.TryGetInt16(out var c))
                    {
                        _cols = c;
                    }

                    if (root.TryGetProperty("rows", out var rows) && rows.TryGetInt16(out var r))
                    {
                        _rows = r;
                    }

                    EnsureSessionExists();
                    BindOutputToUi();
                    PostTheme();
                    break;
                case "data":
                    if (_tab?.Session is { } session
                        && root.TryGetProperty("data", out var dataEl)
                        && dataEl.GetString() is { Length: > 0 } data)
                    {
                        session.Write(data);
                    }

                    break;
                case "resize":
                    if (root.TryGetProperty("cols", out var rc) && rc.TryGetInt16(out var nc))
                    {
                        _cols = nc;
                    }

                    if (root.TryGetProperty("rows", out var rr) && rr.TryGetInt16(out var nr))
                    {
                        _rows = nr;
                    }

                    try
                    {
                        _tab?.Session?.Resize(_cols, _rows);
                    }
                    catch (Exception ex)
                    {
                        App.StartupTrace($"Terminal resize failed: {ex.Message}");
                    }

                    break;
                case "title":
                    if (_tab is not null
                        && !_tab.IsRemote
                        && root.TryGetProperty("title", out var titleEl)
                        && titleEl.GetString() is { Length: > 0 } title)
                    {
                        _tab.Title = title.Length > 48 ? title[..48] : title;
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Terminal web message failed: {ex.Message}");
        }
    }

    private void EnsureSessionExists()
    {
        if (_tab is null || _tab.IsDisposed)
        {
            return;
        }

        if (_tab.Session is not null)
        {
            RegisterSession(_tab, _tab.Session);
            BeginHandshakeWatch(_tab);
            return;
        }

        StartSessionAndBind(clearUi: false);
    }

    private void StartSessionAndBind(bool clearUi)
    {
        if (_tab is null || _tab.IsDisposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_tab.StartupCommandLine))
        {
            ShowError("Terminal startup command is empty.");
            return;
        }

        // Start ConPTY immediately (tool wiring), independent of xterm readiness.
        var session = WorkspaceTerminalBootstrap.StartSession(
            _tab.StartupCommandLine,
            _tab.IsRemote ? null : _tab.WorkingDirectory,
            _cols,
            _rows);
        _tab.Session = session;
        if (clearUi)
        {
            _tab.OutputBuffer.Clear();
            _uiCaughtUp = false;
            PostJson(new { type = "clear" });
        }

        RegisterSession(_tab, session);
        BindOutputToUi();
        BeginHandshakeWatch(_tab);
    }

    private void BindOutputToUi()
    {
        DetachOutputHandler();
        if (_tab?.Session is null)
        {
            return;
        }

        var session = _tab.Session;
        // One-shot catch-up: ConPTY may have started before xterm was ready (tools already use the ring buffer).
        if (_pageReady && !_uiCaughtUp)
        {
            _uiCaughtUp = true;
            var catchUp = _tab.OutputBuffer.Snapshot(maxChars: 256 * 1024);
            if (!string.IsNullOrEmpty(catchUp.Text))
            {
                PostJson(new { type = "clear" });
                PostJson(new { type = "write", data = catchUp.Text });
            }
        }

        _outputHandler = text =>
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Dispatcher.BeginInvoke(() => PostJson(new { type = "write", data = text }));
        };
        session.OutputReceived += _outputHandler;
    }

    private void DetachOutputHandler()
    {
        if (_tab?.Session is not null && _outputHandler is not null)
        {
            try
            {
                _tab.Session.OutputReceived -= _outputHandler;
            }
            catch
            {
                // ignore
            }
        }

        _outputHandler = null;
    }

    private void BeginHandshakeWatch(TerminalWorkspaceTabViewModel tab)
    {
        var handshake = tab.Handshake;
        if (handshake is null)
        {
            return;
        }

        // Start the handshake clock when ConPTY (bridge) is up — not when WebView finishes loading.
        if (!handshake.Completed.IsCompleted)
        {
            handshake.RequireClientWithin(TimeSpan.FromSeconds(5));
        }

        if (handshake.Completed.IsFaulted)
        {
            ShowError(handshake.Completed.Exception?.GetBaseException().Message);
            return;
        }

        if (!handshake.Completed.IsCompleted)
        {
            _ = WatchHandshakeAsync(tab, handshake);
        }
    }

    private async Task WatchHandshakeAsync(TerminalWorkspaceTabViewModel tab, SshPtyHandshakeServer handshake)
    {
        try
        {
            await handshake.Completed.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_tab, tab) || tab.IsDisposed)
            {
                return;
            }

            ShowError(ex.Message);
            App.StartupTrace($"Terminal handshake failed: {ex.Message}");
        }
    }

    private void DisposeCurrentSession()
    {
        if (_tab is null)
        {
            return;
        }

        DetachOutputHandler();
        UnregisterSession(_tab);
        WorkspaceTerminalBootstrap.DisposeSession(_tab.Session);
        _tab.Session = null;
    }

    private void PostTheme()
    {
        var colors = WorkspaceTerminalBootstrap.CreateThemeColors();
        PostJson(new
        {
            type = "theme",
            theme = new
            {
                background = colors.Background,
                foreground = colors.Foreground,
                cursor = colors.Cursor,
                selectionBackground = colors.SelectionBackground,
                scrollThumb = colors.ScrollThumb,
                ansi = colors.Ansi
            }
        });
    }

    private void PostFocus() => PostJson(new { type = "focus" });

    private void PostJson(object payload)
    {
        if (TerminalWebView.CoreWebView2 is null || !_pageReady)
        {
            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            TerminalWebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Terminal post message failed: {ex.Message}");
        }
    }

    private static void EnsureShellConfigured(TerminalWorkspaceTabViewModel tab)
    {
        if (tab.IsRemote || !string.IsNullOrWhiteSpace(tab.StartupCommandLine))
        {
            return;
        }

        var services = (Application.Current as App)?.Services;
        var preferredShell = services?.GetService<AppSettings>()?.Ui.TerminalShell;
        tab.StartupCommandLine = WorkspaceTerminalBootstrap.ResolveStartupCommandLine(preferredShell);
        if (string.IsNullOrWhiteSpace(tab.WorkingDirectory))
        {
            var workspace = services?.GetService<IActiveWorkspaceContext>();
            tab.WorkingDirectory = WorkspaceTerminalBootstrap.ResolveWorkingDirectory(workspace);
        }
    }

    private static string BuildShellCaption(TerminalWorkspaceTabViewModel tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.Caption))
        {
            return tab.Caption;
        }

        var shell = string.IsNullOrWhiteSpace(tab.StartupCommandLine)
            ? "shell"
            : Path.GetFileName(tab.StartupCommandLine);
        if (string.IsNullOrWhiteSpace(tab.WorkingDirectory))
        {
            return shell;
        }

        return $"{shell} · {tab.WorkingDirectory}";
    }

    private static void SyncTabTitle(TerminalWorkspaceTabViewModel tab)
    {
        if (tab.IsRemote || string.IsNullOrWhiteSpace(tab.StartupCommandLine))
        {
            return;
        }

        var shell = Path.GetFileNameWithoutExtension(tab.StartupCommandLine);
        if (string.IsNullOrWhiteSpace(shell))
        {
            return;
        }

        var serial = ExtractTrailingSerial(tab.Title);
        tab.Title = serial is null ? shell : $"{shell} {serial}";
    }

    private static string? ExtractTrailingSerial(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var parts = title.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        var last = parts[^1];
        return int.TryParse(last, out _) ? last : null;
    }

    private void ShowError(string? detail)
    {
        var hasError = !string.IsNullOrWhiteSpace(detail);
        ErrorPanel.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        TerminalWebView.Visibility = hasError ? Visibility.Collapsed : Visibility.Visible;
        ErrorDetail.Text = detail ?? string.Empty;
    }

    private void RegisterSession(TerminalWorkspaceTabViewModel tab, ITerminalPtySession session)
    {
        tab.OutputBuffer.Attach(session);
        _registry ??= TryResolveRegistry();
        _registry?.Register(tab.Id, session, tab.OutputBuffer);
    }

    private void UnregisterSession(TerminalWorkspaceTabViewModel tab)
    {
        tab.OutputBuffer.Detach();
        _registry?.Unregister(tab.Id);
    }

    private static TerminalSessionRegistry? TryResolveRegistry()
    {
        try
        {
            if (Application.Current is App app)
            {
                return app.Services?.GetService<TerminalSessionRegistry>();
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    /// <summary>Called by the pane host when the tab is closed for good.</summary>
    public void TearDown()
    {
        DetachOutputHandler();
        if (_tab is not null)
        {
            UnregisterSession(_tab);
        }

        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        try
        {
            if (TerminalWebView.CoreWebView2 is not null)
            {
                TerminalWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
            }
        }
        catch
        {
            // ignore
        }
    }
}
