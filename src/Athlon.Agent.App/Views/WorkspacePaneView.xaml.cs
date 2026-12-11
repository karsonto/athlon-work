using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Views;

public partial class WorkspacePaneView : UserControl
{
    private readonly ChatHtmlBuilder _htmlBuilder = new();
    private readonly WebBridgeDispatcher _bridge = new();
    private MainShellViewModel? _shell;
    private WorkspaceBridgeHandler? _handler;
    private bool _initialized;
    private Task? _initTask;

    public WorkspacePaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnThemeChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;
        AppCultureManager.CultureChanged -= OnCultureChanged;
        AppCultureManager.CultureChanged += OnCultureChanged;
        ApplyThemeBackground();
        _ = EnsureInitializedAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnThemeChanged;
        AppCultureManager.CultureChanged -= OnCultureChanged;
        _handler?.Dispose();
        _handler = null;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _handler?.Dispose();
        _handler = null;
        _shell = e.NewValue as MainShellViewModel;
        if (_shell is not null)
        {
            _handler = new WorkspaceBridgeHandler(
                _bridge,
                PostToPageAsync,
                () => _initialized,
                _shell,
                Dispatcher);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyThemeBackground();
        if (_initialized && WorkspaceWebView.CoreWebView2 is not null)
        {
            _ = WorkspaceWebView.ExecuteScriptAsync(_htmlBuilder.BuildThemeUpdateScript());
        }
    }

    private void OnCultureChanged(object? sender, EventArgs e) => _handler?.SchedulePushState();

    private void ApplyThemeBackground()
    {
        var bg = AppThemeManager.Current.Chrome.AppBackground;
        WorkspaceWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
    }

    private Task EnsureInitializedAsync()
    {
        if (_initialized)
        {
            return Task.CompletedTask;
        }

        if (_initTask is { IsFaulted: true } or { IsCanceled: true })
        {
            _initTask = null;
        }

        _initTask ??= InitializeWebViewAsync();
        return _initTask;
    }

    private async Task InitializeWebViewAsync()
    {
        await WebView2Initializer.EnsureCoreWebView2Async(WorkspaceWebView).ConfigureAwait(true);
        WorkspaceWebView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
        WorkspaceWebView.CoreWebView2.Settings.IsScriptEnabled = true;
        WorkspaceWebView.CoreWebView2.Settings.IsWebMessageEnabled = true;
        WorkspaceWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        WorkspaceWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

        var assetsDir = ChatMarkdownAssets.AssetsDirectory;
        if (Directory.Exists(assetsDir))
        {
            WorkspaceWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                ChatMarkdownAssets.VirtualHost,
                assetsDir,
                CoreWebView2HostResourceAccessKind.Allow);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavCompleted(object? s, CoreWebView2NavigationCompletedEventArgs args)
        {
            WorkspaceWebView.CoreWebView2.NavigationCompleted -= OnNavCompleted;
            tcs.TrySetResult(args.IsSuccess);
        }

        WorkspaceWebView.CoreWebView2.NavigationCompleted += OnNavCompleted;
        WorkspaceWebView.NavigateToString(_htmlBuilder.BuildShellHtml(viewMode: "workspace"));
        await tcs.Task.ConfigureAwait(true);
        _initialized = true;
        _handler?.SchedulePushState();
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "rpcRequest")
            {
                return;
            }

            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var method = root.TryGetProperty("method", out var methodEl) ? methodEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(method))
            {
                return;
            }

            JsonElement? clonedParams = root.TryGetProperty("params", out var paramsEl)
                ? paramsEl.Clone()
                : null;
            _ = DispatchRpcAsync(id, method, clonedParams);
        }
        catch
        {
            // Ignore malformed messages from the workspace pane.
        }
    }

    private async Task DispatchRpcAsync(string id, string method, JsonElement? parameters)
    {
        try
        {
            var responseJson = await _bridge.DispatchAsync(id, method, parameters).ConfigureAwait(true);
            await PostToPageAsync(responseJson).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await PostToPageAsync(WebBridgeDispatcher.SerializeRpcError(id, ex.Message)).ConfigureAwait(true);
        }
    }

    private Task PostToPageAsync(string json)
    {
        var core = WorkspaceWebView?.CoreWebView2;
        if (core is null)
        {
            return Task.CompletedTask;
        }

        core.PostWebMessageAsJson(json);
        return Task.CompletedTask;
    }
}
