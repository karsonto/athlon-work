using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Browser;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Controls;

public partial class BrowserWorkspaceView : UserControl
{
    private BrowserWorkspaceTabViewModel? _tab;
    private bool _webViewReady;
    private bool _ariaScriptInstalled;
    private BrowserWebViewRegistry? _registry;
    private BrowserDevToolsRegistry? _devToolsRegistry;

    public BrowserWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        AppThemeManager.ThemeChanged += OnAppThemeChanged;
        ApplyThemeBackground();
        _registry ??= TryResolveRegistry();
        await EnsureWebViewAsync().ConfigureAwait(true);
        TryRegisterWebView();
        TryNavigateInitial();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        DetachTab(_tab);
        if (_tab is not null)
        {
            _registry?.Unregister(_tab.Id);
            _devToolsRegistry?.Detach(_tab.Id);
        }
    }

    private void OnAppThemeChanged(object? sender, EventArgs e) => ApplyThemeBackground();

    private void ApplyThemeBackground()
    {
        var bg = AppThemeManager.Current.Chrome.AppBackground;
        BrowserWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_tab is not null)
        {
            _registry?.Unregister(_tab.Id);
            _devToolsRegistry?.Detach(_tab.Id);
        }

        DetachTab(_tab);
        _tab = e.NewValue as BrowserWorkspaceTabViewModel;
        AttachTab(_tab);
        TryRegisterWebView();
        TryNavigateInitial();
    }

    private void AttachTab(BrowserWorkspaceTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        tab.NavigateRequested += OnNavigateRequested;
        tab.ChromeActionRequested += OnChromeActionRequested;
    }

    private void DetachTab(BrowserWorkspaceTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        tab.NavigateRequested -= OnNavigateRequested;
        tab.ChromeActionRequested -= OnChromeActionRequested;
    }

    private async Task EnsureWebViewAsync()
    {
        if (_webViewReady)
        {
            return;
        }

        try
        {
            await WebView2Initializer.EnsureBrowserCoreWebView2Async(BrowserWebView).ConfigureAwait(true);
            BrowserWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            BrowserWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            BrowserWebView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            BrowserWebView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (_tab is not null)
                {
                    _tab.IsLoading = true;
                    if (!string.IsNullOrWhiteSpace(args.Uri))
                    {
                        _tab.AddressText = args.Uri;
                    }
                }
            };
            BrowserWebView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                if (_tab is null || BrowserWebView.CoreWebView2 is null)
                {
                    return;
                }

                _tab.IsLoading = false;
                _tab.NotifyNavigationState(
                    BrowserWebView.CoreWebView2.CanGoBack,
                    BrowserWebView.CoreWebView2.CanGoForward,
                    BrowserWebView.CoreWebView2.Source);
                if (!string.IsNullOrWhiteSpace(BrowserWebView.CoreWebView2.DocumentTitle))
                {
                    _tab.Title = TruncateTitle(BrowserWebView.CoreWebView2.DocumentTitle);
                }

                // Document-created hook covers most navigations; re-inject if the page wiped globals.
                try
                {
                    await EnsureAriaHostScriptOnCurrentDocumentAsync().ConfigureAwait(true);
                }
                catch
                {
                    // Best-effort; ExecuteAriaAsync also injects on demand.
                }
            };
            await EnsureAriaHostScriptAsync().ConfigureAwait(true);
            _webViewReady = true;
            ApplyThemeBackground();
            TryRegisterWebView();
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Browser WebView2 init failed: {ex.Message}");
        }
    }

    private async Task EnsureAriaHostScriptAsync()
    {
        if (_ariaScriptInstalled || BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        var script = BrowserAutomationHost.TryLoadAriaHostScript();
        if (string.IsNullOrWhiteSpace(script))
        {
            App.StartupTrace("Browser ARIA host script missing");
            return;
        }

        await BrowserWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(script)
            .ConfigureAwait(true);
        await EnsureAriaHostScriptOnCurrentDocumentAsync().ConfigureAwait(true);
        _ariaScriptInstalled = true;
    }

    private async Task EnsureAriaHostScriptOnCurrentDocumentAsync()
    {
        if (BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        var script = BrowserAutomationHost.TryLoadAriaHostScript();
        if (string.IsNullOrWhiteSpace(script))
        {
            return;
        }

        try
        {
            var present = await BrowserWebView.CoreWebView2.ExecuteScriptAsync(
                    "(function(){return !!(window.__athlonAria && window.__athlonAria.__version==='2' && typeof window.__athlonAria.invoke==='function');})()")
                .ConfigureAwait(true);
            if (string.Equals(present, "true", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await BrowserWebView.CoreWebView2.ExecuteScriptAsync(script).ConfigureAwait(true);
        }
        catch
        {
            // Current document may not be ready; document-created hook covers navigations.
        }
    }

    private void TryRegisterWebView()
    {
        if (_tab is null || !_webViewReady || BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        _registry ??= TryResolveRegistry();
        _registry?.Register(_tab.Id, BrowserWebView.CoreWebView2);
        _ = AttachDevToolsAsync(_tab.Id, BrowserWebView.CoreWebView2);
    }

    private async Task AttachDevToolsAsync(Guid tabId, CoreWebView2 webView)
    {
        try
        {
            _devToolsRegistry ??= TryResolveDevToolsRegistry();
            if (_devToolsRegistry is null)
            {
                return;
            }

            await _devToolsRegistry.AttachAsync(tabId, webView).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Browser DevTools attach failed: {ex.Message}");
        }
    }

    private static BrowserWebViewRegistry? TryResolveRegistry()
    {
        try
        {
            if (Application.Current is App app)
            {
                return app.Services?.GetService<BrowserWebViewRegistry>();
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private static BrowserDevToolsRegistry? TryResolveDevToolsRegistry()
    {
        try
        {
            if (Application.Current is App app)
            {
                return app.Services?.GetService<BrowserDevToolsRegistry>();
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private void TryNavigateInitial()
    {
        if (_tab is null || !_webViewReady)
        {
            return;
        }

        // Prefer the last committed navigation URL so remounting after a session switch restores
        // the page the tab was on, not a stale address-bar draft.
        var url = BrowserWorkspaceTabViewModel.NormalizeUrl(
            !string.IsNullOrWhiteSpace(_tab.CurrentUrl) ? _tab.CurrentUrl : _tab.AddressText);
        if (!string.IsNullOrWhiteSpace(url))
        {
            NavigateTo(url);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // target=_blank and window.open otherwise become a WebView2 window outside the workspace.
        e.Handled = true;
        if (!TryGetPopupUrl(e.Uri, out var url))
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            OpenInWorkspaceTab(url);
            return;
        }

        Dispatcher.BeginInvoke(() => OpenInWorkspaceTab(url));
    }

    private static void OpenInWorkspaceTab(string url)
    {
        try
        {
            if (Application.Current is App app)
            {
                app.Services?.GetService<WorkspacePaneViewModel>()?.OpenUrlInBrowserTab(url);
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Browser popup open failed: {ex.Message}");
        }
    }

    private static bool TryGetPopupUrl(string? uri, out string url)
    {
        url = string.Empty;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var absolute)
            || (absolute.Scheme != Uri.UriSchemeHttp
                && absolute.Scheme != Uri.UriSchemeHttps
                && absolute.Scheme != Uri.UriSchemeFile))
        {
            return false;
        }

        url = absolute.AbsoluteUri;
        return true;
    }

    private void OnNavigateRequested(object? sender, string url) => NavigateTo(url);

    private void OnChromeActionRequested(object? sender, BrowserChromeAction action)
    {
        if (BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        switch (action)
        {
            case BrowserChromeAction.Back when BrowserWebView.CoreWebView2.CanGoBack:
                BrowserWebView.CoreWebView2.GoBack();
                break;
            case BrowserChromeAction.Forward when BrowserWebView.CoreWebView2.CanGoForward:
                BrowserWebView.CoreWebView2.GoForward();
                break;
            case BrowserChromeAction.Reload:
                _ = ReloadAsync();
                break;
        }
    }

    private async Task ReloadAsync()
    {
        if (BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            await BrowserDocumentLoad.ReloadAsync(BrowserWebView.CoreWebView2, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Browser reload failed: {ex.Message}");
        }
    }

    private void NavigateTo(string url)
    {
        if (!_webViewReady || BrowserWebView.CoreWebView2 is null || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _ = NavigateToAsync(url);
    }

    private async Task NavigateToAsync(string url)
    {
        if (BrowserWebView.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            await BrowserDocumentLoad.NavigateAsync(BrowserWebView.CoreWebView2, url, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Browser navigate failed: {ex.Message}");
        }
    }

    private void AddressBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _tab is not null)
        {
            _tab.NavigateCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static string TruncateTitle(string title)
    {
        const int max = 24;
        return title.Length <= max ? title : title[..(max - 1)] + "…";
    }
}
