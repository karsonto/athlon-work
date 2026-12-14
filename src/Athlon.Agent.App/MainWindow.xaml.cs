using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    private readonly PageViewFactory _pageViewFactory;
    private readonly Services.ComputerUse.ComputerUseOverlayRegistry _computerUseOverlayRegistry;
    private readonly IRuntimeDiagnosticEventSink _runtimeDiagnosticEventSink;
    private readonly IAgentRunContextAccessor _runContextAccessor;
    private bool _shutdownInProgress;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly RoutedEventHandler _loadedHandler;
    private readonly CancelEventHandler _closingHandler;
    private Windows.ComputerUseOverlayWindow? _computerUseOverlayWindow;
    private WindowState? _preComputerUseWindowState;

    private ComposerBridgeHandler? _composerBridge;
    private SidebarBridgeHandler? _sidebarBridge;
    private WorkspaceBridgeHandler? _workspaceBridge;
    private ShellLayoutBridgeHandler? _layoutBridge;
    private EditorBridgeHandler? _editorBridge;

    public MainWindow(
        MainShellViewModel viewModel,
        ClipboardImageAttachmentReader clipboardImageReader,
        PageViewFactory pageViewFactory,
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
        _pageViewFactory = pageViewFactory;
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
        UnifiedShellWebView.TtsController = _chatTtsController;

        _composerBridge = new ComposerBridgeHandler(UnifiedShellWebView, _viewModel);
        _sidebarBridge = new SidebarBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _workspaceBridge = new WorkspaceBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _layoutBridge = new ShellLayoutBridgeHandler(
            UnifiedShellWebView.Bridge,
            UnifiedShellWebView.PostRawJsonAsync,
            () => UnifiedShellWebView.IsShellInitialized,
            _viewModel,
            Dispatcher);
        _layoutBridge.NativeSlotChanged += OnNativeSlotChanged;
        _editorBridge = new EditorBridgeHandler(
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
        _workspaceBridge?.SchedulePushState();
        _layoutBridge?.SchedulePushState();
        _editorBridge?.SchedulePushState();
    }

    private void OnNativeSlotChanged(object? sender, NativeSlotRect rect)
    {
        ExecuteOnUiThread(() => ApplyNativeSlotRect(rect));
    }

    private void ApplyNativeSlotRect(NativeSlotRect rect)
    {
        var show = rect.Visible
            && _viewModel.CurrentPage == AppPage.Chat
            && rect.Width > 0
            && rect.Height > 0;

        if (!show)
        {
            NativeSlotHost.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(NativeSlotHost, rect.X);
        Canvas.SetTop(NativeSlotHost, rect.Y);
        NativeSlotHost.Width = rect.Width;
        NativeSlotHost.Height = rect.Height;
        NativeSlotHost.Visibility = Visibility.Visible;
    }

    private void SyncHostPageMode()
    {
        var isChat = _viewModel.CurrentPage == AppPage.Chat;
        if (isChat)
        {
            Grid.SetColumnSpan(UnifiedShellWebView, 2);
            MainWorkspaceCard.Visibility = Visibility.Collapsed;
            NativePageSidebarSplitter.Visibility = Visibility.Collapsed;
            NavigationSidebarCollapsedRail.Visibility = Visibility.Collapsed;
            NavigationSidebarColumn.MinWidth = 0;
            NavigationSidebarColumn.Width = new GridLength(0);
            if (_layoutBridge is not null)
            {
                ApplyNativeSlotRect(_layoutBridge.NativeSlot);
            }
            return;
        }

        // Transition mode: keep React sidebar in column 0, host native WPF page in column 1.
        NativeSlotHost.Visibility = Visibility.Collapsed;
        Grid.SetColumnSpan(UnifiedShellWebView, 1);
        var sidebarVisible = _viewModel.IsNavigationSidebarVisible;
        NavigationSidebarColumn.MinWidth = sidebarVisible
            ? MainShellViewModel.NavigationSidebarMinWidth
            : 0;
        NavigationSidebarColumn.MaxWidth = MainShellViewModel.NavigationSidebarMaxWidth;
        NavigationSidebarColumn.Width = sidebarVisible
            ? new GridLength(_viewModel.NavigationSidebarWidth)
            : new GridLength(0);
        MainWorkspaceCard.Visibility = Visibility.Visible;
        NativePageSidebarSplitter.Visibility = sidebarVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        NavigationSidebarCollapsedRail.Visibility = sidebarVisible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void NativePageSidebarSplitter_OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_viewModel.CurrentPage == AppPage.Chat || !_viewModel.IsNavigationSidebarVisible)
        {
            return;
        }

        var width = NavigationSidebarColumn.ActualWidth;
        if (width < MainShellViewModel.NavigationSidebarMinWidth)
        {
            return;
        }

        _viewModel.UpdateNavigationSidebarWidth(width);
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

        if (_layoutBridge is not null)
        {
            _layoutBridge.NativeSlotChanged -= OnNativeSlotChanged;
            _layoutBridge.Dispose();
            _layoutBridge = null;
        }

        _editorBridge?.Dispose();
        _editorBridge = null;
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
            or nameof(MainShellViewModel.CurrentPageView)
            or nameof(MainShellViewModel.IsNavigationSidebarVisible)
            or nameof(MainShellViewModel.NavigationSidebarWidth))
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

    private void HelpAboutMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        var about = new Windows.AboutWindow
        {
            Owner = this
        };
        about.ShowDialog();
    }
}
