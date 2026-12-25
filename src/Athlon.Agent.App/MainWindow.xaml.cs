using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
    private readonly Services.ComputerUse.ComputerUseCaptureGate _captureGate;
    private readonly Services.ComputerUse.ComputerUseMonitorFeed _monitorFeed;
    private readonly Services.ComputerUse.ComputerUseMirror _mirror;
    private readonly Athlon.Agent.Core.ComputerUse.ComputerUsePointerGate _pointerGate;
    private readonly IRuntimeDiagnosticEventSink _runtimeDiagnosticEventSink;
    private readonly IAgentRunContextAccessor _runContextAccessor;
    private readonly Services.KeepAwakeService _keepAwake;
    private bool _shutdownInProgress;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly RoutedEventHandler _loadedHandler;
    private readonly CancelEventHandler _closingHandler;
    private RecordWindowHost? _recordWindowHost;
    private Windows.ComputerUseMonitorWindow? _computerUseMonitor;

    private ComposerBridgeHandler? _composerBridge;
    private ChatRewriteBridgeHandler? _rewriteBridge;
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
        Services.ComputerUse.ComputerUseCaptureGate captureGate,
        Services.ComputerUse.ComputerUseMonitorFeed monitorFeed,
        Services.ComputerUse.ComputerUseMirror mirror,
        Athlon.Agent.Core.ComputerUse.ComputerUsePointerGate pointerGate,
        IAgentRunContextAccessor runContextAccessor,
        IRuntimeDiagnosticEventSink runtimeDiagnosticEventSink,
        ChatTtsController chatTtsController,
        Services.KeepAwakeService keepAwake)
    {
        _ = clipboardImageReader;
        App.StartupTrace("MainWindow constructor entered");
        InitializeComponent();
        App.StartupTrace("MainWindow InitializeComponent completed");
        Behaviors.MaximizedWindowWorkArea.Attach(this);
        _viewModel = viewModel;
        _chatTtsController = chatTtsController;
        _shutdownCoordinator = shutdownCoordinator;
        _captureGate = captureGate;
        _monitorFeed = monitorFeed;
        _mirror = mirror;
        _pointerGate = pointerGate;
        _runContextAccessor = runContextAccessor;
        _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;
        _keepAwake = keepAwake;
        DataContext = _viewModel;

        _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
        _loadedHandler = OnMainWindowLoaded;
        _closingHandler = OnMainWindowClosing;
        _viewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        Loaded += _loadedHandler;
        Closing += _closingHandler;
        PreviewMouseDown += OnMainWindowPreviewMouseDown;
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
        _rewriteBridge = new ChatRewriteBridgeHandler(
            UnifiedShellWebView.Bridge,
            new ChatTurnRewriteService(_viewModel),
            UnifiedShellWebView.Dispatcher,
            afterRewrite: () => _composerBridge?.SchedulePushState());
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
            notifyComposerPush: () => _composerBridge?.SchedulePushState(),
            dismissNativeMenus: DismissNativeMenus);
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
            Dispatcher,
            keepAwake: _keepAwake);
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
        _rewriteBridge?.Dispose();
        _rewriteBridge = null;
        _composerBridge?.Dispose();
        _composerBridge = null;

        _viewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        Loaded -= _loadedHandler;
        Closing -= _closingHandler;
        PreviewMouseDown -= OnMainWindowPreviewMouseDown;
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

    private void OnMainWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideOpenNativeMenu(e.OriginalSource as DependencyObject))
        {
            return;
        }

        DismissNativeMenus();
        _ = UnifiedShellWebView.PostHostEventAsync(WebBridgeMethods.HostEvents.DismissOverlays);
    }

    private void DismissNativeMenus()
    {
        _composerBridge?.CloseNativeMenus();
        if (_viewModel.WorkspacePane.IsAddMenuOpen)
        {
            _viewModel.WorkspacePane.IsAddMenuOpen = false;
        }
    }

    private static bool IsInsideOpenNativeMenu(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.ContextMenu or Popup)
            {
                return true;
            }

            source = GetParentObject(source);
        }

        return false;
    }

    /// <summary>
    /// Popup and ContextMenu content lives outside the owner's visual tree, so a visual-only walk
    /// never reaches the Popup. Fall back to logical parents so a click on Computer Use inside the
    /// add-tab menu is not treated as an outside click that closes the menu before the command runs.
    /// </summary>
    private static DependencyObject? GetParentObject(DependencyObject source)
    {
        if (source is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(source);
            if (visualParent is not null)
            {
                return visualParent;
            }
        }

        if (source is FrameworkElement element)
        {
            if (element.Parent is not null)
            {
                return element.Parent;
            }

            if (element.TemplatedParent is not null)
            {
                return element.TemplatedParent;
            }
        }

        if (source is FrameworkContentElement content)
        {
            if (content.Parent is not null)
            {
                return content.Parent;
            }

            if (content.TemplatedParent is not null)
            {
                return content.TemplatedParent;
            }
        }

        return LogicalTreeHelper.GetParent(source);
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

        if (e.PropertyName == nameof(MainShellViewModel.IsComputerUseActive))
        {
            ExecuteOnUiThread(SyncComputerUseMonitor);
        }
    }

    /// <summary>
    /// Keeps the floating monitor in step with the computer-use switch.
    ///
    /// It shows the frame the agent last reasoned from, so a run can be watched without reading the
    /// transcript. It also registers with the capture gate: a topmost window of ours that landed in
    /// the agent's own screenshot would be reasoned about — and clicked — as if it were the target.
    /// </summary>
    private void SyncComputerUseMonitor()
    {
        if (!_viewModel.IsComputerUseActive)
        {
            if (_computerUseMonitor is { } closing)
            {
                _captureGate.Unregister(closing);
                _computerUseMonitor = null;
                try
                {
                    closing.Close();
                }
                catch (InvalidOperationException)
                {
                    // The preview is already closing; a second Close() would crash the shell.
                }
            }

            // Keyboard focus never left the composer if the preview is a no-activate tool window.
            // Still put the caret back after Close returns; focusing WebView2 on the same tick as
            // HWND teardown is what made the shell crash after the preview disappeared.
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, RestoreComposerAfterMonitorClosed);
            }

            return;
        }

        if (_computerUseMonitor is { } existing)
        {
            if (existing.IsLoaded)
            {
                return;
            }

            _captureGate.Unregister(existing);
            _computerUseMonitor = null;
        }

        var monitor = new Windows.ComputerUseMonitorWindow(_viewModel, _monitorFeed, _mirror, _pointerGate)
        {
            Owner = this
        };
        _captureGate.Register(monitor);
        monitor.Closed += (_, _) =>
        {
            _captureGate.Unregister(monitor);
            if (ReferenceEquals(_computerUseMonitor, monitor))
            {
                _computerUseMonitor = null;
            }
        };
        _computerUseMonitor = monitor;
        monitor.Show();
    }

    private void RestoreComposerAfterMonitorClosed()
    {
        if (!IsVisible || _viewModel.IsComputerUseActive)
        {
            return;
        }

        if (!IsActive)
        {
            Activate();
        }

        UnifiedShellWebView.FocusShell();
        _viewModel.ChatPage.RequestFocusComposer();
    }

}
