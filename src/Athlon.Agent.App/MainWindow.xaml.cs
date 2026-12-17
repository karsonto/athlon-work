using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Threading;
using Athlon.Agent.App.Controls;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.RuntimeDiagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Athlon.Agent.App;

public partial class MainWindow : Window
{
    private readonly MainShellViewModel _viewModel;
    private readonly ChatTtsController _chatTtsController;
    private readonly MainWindowShutdownCoordinator _shutdownCoordinator;
    private readonly Services.ComputerUse.ComputerUseOverlayRegistry _computerUseOverlayRegistry;
    private readonly IRuntimeDiagnosticEventSink _runtimeDiagnosticEventSink;
    private readonly IAgentRunContextAccessor _runContextAccessor;
    private bool _shutdownInProgress;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly RoutedEventHandler _loadedHandler;
    private readonly CancelEventHandler _closingHandler;
    private Windows.ComputerUseOverlayWindow? _computerUseOverlayWindow;
    private WindowState? _preComputerUseWindowState;
    private RecordWindowHost? _recordWindowHost;

    private ComposerBridgeHandler? _composerBridge;
    private SidebarBridgeHandler? _sidebarBridge;
    private WorkspaceBridgeHandler? _workspaceBridge;
    private ShellLayoutBridgeHandler? _layoutBridge;
    private EditorBridgeHandler? _editorBridge;
    private SkillHubBridgeHandler? _skillHubBridge;
    private SettingsBridgeHandler? _settingsBridge;
    private KnowledgeBridgeHandler? _knowledgeBridge;
    private TeamsBridgeHandler? _teamsBridge;
    private bool _startupMaximizeDone;
    private DispatcherTimer? _startupMaximizeFallback;

    public MainWindow(
        MainShellViewModel viewModel,
        ClipboardImageAttachmentReader clipboardImageReader,
        MainWindowShutdownCoordinator shutdownCoordinator,
        Services.ComputerUse.ComputerUseOverlayRegistry computerUseOverlayRegistry,
        IAgentRunContextAccessor runContextAccessor,
        IRuntimeDiagnosticEventSink runtimeDiagnosticEventSink,
        ChatTtsController chatTtsController)
    {
        _ = clipboardImageReader;
        App.StartupTrace("MainWindow constructor entered");
        InitializeComponent();
        App.StartupTrace("MainWindow InitializeComponent completed");
        Behaviors.MaximizedWindowWorkArea.Attach(this);
        _viewModel = viewModel;
        _chatTtsController = chatTtsController;
        _shutdownCoordinator = shutdownCoordinator;
        _computerUseOverlayRegistry = computerUseOverlayRegistry;
        _runContextAccessor = runContextAccessor;
        _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;
        DataContext = _viewModel;

        _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
        _loadedHandler = OnMainWindowLoaded;
        _closingHandler = OnMainWindowClosing;
        _viewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        Loaded += _loadedHandler;
        Closing += _closingHandler;
        Closed += OnMainWindowClosed;
        App.StartupTrace("MainWindow DataContext assigned");
    }

    private void ExecuteOnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.InvokeAsync(action);
    }

    private void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        UnifiedShellWebView.ShellViewMode = "shell";
        UnifiedShellWebView.InitializationFailed += OnChatWebViewInitializationFailed;
        UnifiedShellWebView.ScriptExecutionFailed += OnChatWebViewScriptExecutionFailed;
        UnifiedShellWebView.ShellReady += OnUnifiedShellReady;
        UnifiedShellWebView.ShellPainted += OnUnifiedShellPainted;
        UnifiedShellWebView.TtsController = _chatTtsController;
        StateChanged += OnMainWindowStateChanged;

        _composerBridge = new ComposerBridgeHandler(UnifiedShellWebView, UnifiedShellWebView, _viewModel);
        _sidebarBridge = new SidebarBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);

        var workspaceWeb = WorkspacePaneHost.ReactHost;
        workspaceWeb.ShellReady += OnWorkspaceShellReady;
        _workspaceBridge = new WorkspaceBridgeHandler(
            workspaceWeb.Bridge,
            workspaceWeb.PostRawJsonAsync,
            () => workspaceWeb.IsShellInitialized,
            _viewModel,
            Dispatcher);

        _layoutBridge = new ShellLayoutBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher,
            notifyComposerPush: () => _composerBridge?.SchedulePushState());
        _recordWindowHost = new RecordWindowHost(
            this,
            (eventName, payload) => UnifiedShellWebView.PostHostEventAsync(eventName, payload));
        _layoutBridge.RecordWindow = _recordWindowHost;
        _editorBridge = new EditorBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _skillHubBridge = new SkillHubBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _settingsBridge = new SettingsBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _knowledgeBridge = new KnowledgeBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _teamsBridge = new TeamsBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);

        _viewModel.AttachChatView(UnifiedShellWebView);
        RegisterChatScrollService(UnifiedShellWebView);
        SyncHostPageMode();
        _viewModel.StartUpdatePolling();
        App.StartupTrace("MainWindow unified shell ready");
    }

    private void OnUnifiedShellReady(object? sender, EventArgs e)
    {
        _sidebarBridge?.SchedulePushState();
        _layoutBridge?.SchedulePushState();
        _editorBridge?.SchedulePushState();
        _skillHubBridge?.SchedulePushState();
        _settingsBridge?.SchedulePushState();
        _knowledgeBridge?.SchedulePushState();
        _teamsBridge?.SchedulePushState();

        // ShellReady is NavigationCompleted only — too early to maximize (blacks out WebView2).
        // Wait for React shellPainted; fall back after a short delay if the signal never arrives.
        ScheduleStartupMaximizeFallback();
    }

    private void OnUnifiedShellPainted(object? sender, EventArgs e)
    {
        TryMaximizeAfterShellPaint("shellPainted");
    }

    private void ScheduleStartupMaximizeFallback()
    {
        if (_startupMaximizeDone)
        {
            return;
        }

        _startupMaximizeFallback ??= new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _startupMaximizeFallback.Tick -= OnStartupMaximizeFallbackTick;
        _startupMaximizeFallback.Tick += OnStartupMaximizeFallbackTick;
        _startupMaximizeFallback.Stop();
        _startupMaximizeFallback.Start();
    }

    private void OnStartupMaximizeFallbackTick(object? sender, EventArgs e)
    {
        _startupMaximizeFallback?.Stop();
        TryMaximizeAfterShellPaint("fallback");
    }

    private void TryMaximizeAfterShellPaint(string reason)
    {
        if (_startupMaximizeDone)
        {
            return;
        }

        _startupMaximizeDone = true;
        _startupMaximizeFallback?.Stop();
        App.StartupTrace($"MainWindow maximize after shell paint ({reason})");

        // Opening Maximized with WindowStyle=None + WindowChrome blacks out WebView2
        // unless a real paint frame already happened (same lesson as TeamTrace).
        if (WindowState != WindowState.Maximized)
        {
            WindowState = WindowState.Maximized;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () =>
            {
                UnifiedShellWebView.NudgeComposition();
                WorkspacePaneHost.ReactHost.NudgeComposition();
            });
    }

    private void OnMainWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Maximized)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () =>
            {
                UnifiedShellWebView.NudgeComposition();
                WorkspacePaneHost.ReactHost.NudgeComposition();
            });
    }

    private void OnWorkspaceShellReady(object? sender, EventArgs e)
    {
        _workspaceBridge?.SchedulePushState();
    }

    private void SyncHostPageMode()
    {
        var page = _viewModel.CurrentPage;
        var reactHosted = ReactHostedPages.Contains(page);
        if (reactHosted)
        {
            NavigationSidebarColumn.MinWidth = 0;
            NavigationSidebarColumn.MaxWidth = MainShellViewModel.NavigationSidebarMaxWidth;
            NavigationSidebarColumn.Width = new GridLength(0);

            // React shell draws sidebar|content inside the main column; workspace is native WPF (Chat only).
            // Critical: keep ColumnSpan=1 so WebView2 never covers column 2.
            Grid.SetColumn(UnifiedShellWebView, 1);
            Grid.SetColumnSpan(UnifiedShellWebView, 1);

            var isChat = page == AppPage.Chat;
            var workspaceVisible = isChat && _viewModel.IsContextSidebarVisible;
            var maximized = isChat && _viewModel.IsWorkspaceMaximized && workspaceVisible;
            if (maximized)
            {
                // Hide the chat WebView2 so its HWND cannot paint over the maximized browser/terminal.
                UnifiedShellWebView.Visibility = Visibility.Collapsed;
                MainContentColumn.MinWidth = 0;
                MainContentColumn.Width = new GridLength(0);
                ContextSidebarColumn.MinWidth = 0;
                // Drop the normal 960px cap so the workspace can fill the window.
                ContextSidebarColumn.MaxWidth = double.PositiveInfinity;
                ContextSidebarColumn.Width = new GridLength(1, GridUnitType.Star);
                ContextSidebarPanel.Visibility = Visibility.Visible;
                ContextSidebarSplitter.Visibility = Visibility.Collapsed;
                ContextSidebarCollapsedRail.Visibility = Visibility.Collapsed;
            }
            else if (workspaceVisible)
            {
                UnifiedShellWebView.Visibility = Visibility.Visible;
                MainContentColumn.MinWidth = 0;
                MainContentColumn.Width = new GridLength(1, GridUnitType.Star);
                ContextSidebarColumn.MinWidth = MainShellViewModel.ContextSidebarMinWidth;
                ContextSidebarColumn.MaxWidth = MainShellViewModel.ContextSidebarMaxWidth;
                ContextSidebarColumn.Width = new GridLength(_viewModel.ContextSidebarWidth);
                ContextSidebarPanel.Visibility = Visibility.Visible;
                ContextSidebarSplitter.Visibility = Visibility.Visible;
                ContextSidebarCollapsedRail.Visibility = Visibility.Collapsed;
            }
            else
            {
                UnifiedShellWebView.Visibility = Visibility.Visible;
                MainContentColumn.MinWidth = 0;
                MainContentColumn.Width = new GridLength(1, GridUnitType.Star);
                ContextSidebarColumn.MinWidth = 0;
                ContextSidebarColumn.MaxWidth = MainShellViewModel.ContextSidebarMaxWidth;
                ContextSidebarColumn.Width = new GridLength(0);
                ContextSidebarPanel.Visibility = Visibility.Collapsed;
                ContextSidebarSplitter.Visibility = Visibility.Collapsed;
                // Collapsed rail only for Chat (workspace tools). Other React pages hide workspace entirely.
                ContextSidebarCollapsedRail.Visibility = isChat ? Visibility.Visible : Visibility.Collapsed;
            }

            return;
        }

        // All AppPage values are React-hosted; keep a safe fallback that mirrors Chat layout.
        UnifiedShellWebView.Visibility = Visibility.Visible;
        NavigationSidebarColumn.MinWidth = 0;
        NavigationSidebarColumn.Width = new GridLength(0);
        Grid.SetColumn(UnifiedShellWebView, 1);
        Grid.SetColumnSpan(UnifiedShellWebView, 1);
        ContextSidebarPanel.Visibility = Visibility.Collapsed;
        ContextSidebarSplitter.Visibility = Visibility.Collapsed;
        ContextSidebarCollapsedRail.Visibility = Visibility.Collapsed;
        ContextSidebarColumn.MinWidth = 0;
        ContextSidebarColumn.Width = new GridLength(0);
        MainContentColumn.MinWidth = 0;
        MainContentColumn.Width = new GridLength(1, GridUnitType.Star);
    }

    private void ContextSidebarSplitter_OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_viewModel.CurrentPage != AppPage.Chat
            || !_viewModel.IsContextSidebarVisible
            || _viewModel.IsWorkspaceMaximized)
        {
            return;
        }

        var width = ContextSidebarColumn.ActualWidth;
        if (width < MainShellViewModel.ContextSidebarMinWidth)
        {
            return;
        }

        _viewModel.UpdateContextSidebarWidth(width);
        _ = _viewModel.PersistUiLayoutForSidebarAsync();
    }

    private void OnChatWebViewInitializationFailed(object? sender, string message)
    {
        _viewModel.ShowShellToast(message, ShellToastKind.Error);

        var context = _runContextAccessor.Current;
        var evt = new RuntimeDiagnosticEvent(
            eventId: "",
            ts: default,
            sequence: 0,
            sessionId: context?.SessionId,
            runId: context?.RunId,
            turnId: null,
            attemptId: null,
            parentAttemptId: null,
            toolCallId: null,
            messageId: null,
            component: RuntimeDiagnosticComponent.UiWebview,
            phase: RuntimeDiagnosticPhase.Initialize,
            eventType: "ui.webview_init_failed",
            severity: RuntimeDiagnosticSeverity.Error,
            errorCode: RuntimeDiagnosticErrorCodes.UiWebviewInitFailed,
            message: message);
        _ = _runtimeDiagnosticEventSink.EnqueueAsync(evt, CancellationToken.None);
    }

    private void OnChatWebViewScriptExecutionFailed(object? sender, string message)
    {
        var context = _runContextAccessor.Current;
        var evt = new RuntimeDiagnosticEvent(
            eventId: "",
            ts: default,
            sequence: 0,
            sessionId: context?.SessionId,
            runId: context?.RunId,
            turnId: null,
            attemptId: null,
            parentAttemptId: null,
            toolCallId: null,
            messageId: null,
            component: RuntimeDiagnosticComponent.UiWebview,
            phase: RuntimeDiagnosticPhase.Invoke,
            eventType: "ui.webview_script_failed",
            severity: RuntimeDiagnosticSeverity.Error,
            errorCode: RuntimeDiagnosticErrorCodes.UiWebviewScriptFailed,
            message: message);
        _ = _runtimeDiagnosticEventSink.EnqueueAsync(evt, CancellationToken.None);
    }

    private static void RegisterChatScrollService(WebChatView webChat)
    {
        if (Application.Current is not App { Services: { } services })
        {
            return;
        }

        var chatScrollService = services.GetService<IChatScrollService>();
        chatScrollService?.Register(
            () => _ = webChat.ScrollToBottomAsync(),
            () => _ = webChat.ScrollToBottomImmediateAsync());
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.StopUpdatePolling();
        CloseComputerUseOverlay(restoreMainWindow: false);

        UnifiedShellWebView.InitializationFailed -= OnChatWebViewInitializationFailed;
        UnifiedShellWebView.ScriptExecutionFailed -= OnChatWebViewScriptExecutionFailed;
        UnifiedShellWebView.ShellReady -= OnUnifiedShellReady;
        UnifiedShellWebView.ShellPainted -= OnUnifiedShellPainted;
        WorkspacePaneHost.ReactHost.ShellReady -= OnWorkspaceShellReady;
        StateChanged -= OnMainWindowStateChanged;
        if (_startupMaximizeFallback is not null)
        {
            _startupMaximizeFallback.Stop();
            _startupMaximizeFallback.Tick -= OnStartupMaximizeFallbackTick;
            _startupMaximizeFallback = null;
        }

        _layoutBridge?.Dispose();
        _layoutBridge = null;

        _editorBridge?.Dispose();
        _editorBridge = null;
        _skillHubBridge?.Dispose();
        _skillHubBridge = null;
        _settingsBridge?.Dispose();
        _settingsBridge = null;
        _knowledgeBridge?.Dispose();
        _knowledgeBridge = null;
        _teamsBridge?.Dispose();
        _teamsBridge = null;
        _workspaceBridge?.Dispose();
        _workspaceBridge = null;
        _sidebarBridge?.Dispose();
        _sidebarBridge = null;
        _composerBridge?.Dispose();
        _composerBridge = null;

        _viewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        Loaded -= _loadedHandler;
        Closing -= _closingHandler;
    }

    internal void ShowShutdownOverlay() =>
        ShutdownOverlay.Visibility = Visibility.Visible;

    private async void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdownInProgress)
        {
            return;
        }

        if (!await _shutdownCoordinator.TryCloseAsync(this, _viewModel, e).ConfigureAwait(true))
        {
            return;
        }

        _shutdownInProgress = true;
        Application.Current.Shutdown();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainShellViewModel.CurrentPage)
            or nameof(MainShellViewModel.IsNavigationSidebarVisible)
            or nameof(MainShellViewModel.NavigationSidebarWidth)
            or nameof(MainShellViewModel.IsContextSidebarVisible)
            or nameof(MainShellViewModel.ContextSidebarWidth)
            or nameof(MainShellViewModel.IsWorkspaceMaximized))
        {
            ExecuteOnUiThread(SyncHostPageMode);
        }

        if (e.PropertyName == nameof(MainShellViewModel.IsComputerUseOverlayActive))
        {
            ExecuteOnUiThread(SyncComputerUseOverlay);
        }

        if (e.PropertyName == nameof(MainShellViewModel.IsBusy)
            && _viewModel.IsComputerUseOverlayActive
            && !_viewModel.IsBusy)
        {
            ExecuteOnUiThread(() => _computerUseOverlayWindow?.FocusComposer());
        }
    }

    private void SyncComputerUseOverlay()
    {
        if (_viewModel.IsComputerUseOverlayActive)
        {
            ShowComputerUseOverlay();
            return;
        }

        CloseComputerUseOverlay(restoreMainWindow: false);
    }

    private void ShowComputerUseOverlay()
    {
        if (_computerUseOverlayWindow is { IsLoaded: true })
        {
            _computerUseOverlayWindow.Activate();
            _computerUseOverlayWindow.FocusComposer();
            return;
        }

        _preComputerUseWindowState = WindowState == WindowState.Minimized
            ? WindowState.Normal
            : WindowState;
        WindowState = WindowState.Minimized;
        var overlay = new Windows.ComputerUseOverlayWindow(_viewModel);
        overlay.PromptSubmitted += OnComputerUsePromptSubmitted;
        overlay.Closed += OnComputerUseOverlayClosed;
        _computerUseOverlayWindow = overlay;
        _computerUseOverlayRegistry.Register(overlay);
        overlay.Show();
        overlay.FocusComposer();
    }

    private async void OnComputerUsePromptSubmitted(object? sender, string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        await _viewModel.SendComputerUseAsync(prompt).ConfigureAwait(true);
    }

    private void OnComputerUseOverlayClosed(object? sender, EventArgs e)
    {
        if (_computerUseOverlayWindow is not null)
        {
            _computerUseOverlayRegistry.Unregister(_computerUseOverlayWindow);
            _computerUseOverlayWindow.PromptSubmitted -= OnComputerUsePromptSubmitted;
            _computerUseOverlayWindow.Closed -= OnComputerUseOverlayClosed;
            _computerUseOverlayWindow = null;
        }

        _viewModel.EndComputerUseOverlay();
        if (_viewModel.IsBusy && _viewModel.StopCommand.CanExecute(null))
        {
            _viewModel.StopCommand.Execute(null);
        }

        RestoreMainWindowAfterComputerUse();
    }

    private void CloseComputerUseOverlay(bool restoreMainWindow)
    {
        if (_computerUseOverlayWindow is null)
        {
            if (restoreMainWindow)
            {
                _viewModel.EndComputerUseOverlay();
                RestoreMainWindowAfterComputerUse();
            }
            return;
        }

        var window = _computerUseOverlayWindow;
        _computerUseOverlayRegistry.Unregister(window);
        window.PromptSubmitted -= OnComputerUsePromptSubmitted;
        window.Closed -= OnComputerUseOverlayClosed;
        _computerUseOverlayWindow = null;
        window.Close();
        if (restoreMainWindow)
        {
            _viewModel.EndComputerUseOverlay();
            RestoreMainWindowAfterComputerUse();
        }
        else
        {
            _preComputerUseWindowState = null;
        }
    }

    private void RestoreMainWindowAfterComputerUse()
    {
        if (_shutdownInProgress)
        {
            _preComputerUseWindowState = null;
            return;
        }

        var restore = _preComputerUseWindowState ?? WindowState.Normal;
        _preComputerUseWindowState = null;
        WindowState = restore == WindowState.Minimized ? WindowState.Normal : restore;
        Activate();
    }

}
