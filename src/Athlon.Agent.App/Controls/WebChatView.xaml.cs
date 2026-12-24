using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.App.Services.Streaming;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Core.Streaming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Controls;

public partial class WebChatView : UserControl, IReactShellHost, IChatTimelineSurface
{
    private readonly ChatHtmlBuilder _htmlBuilder = new();
    private readonly WebBridgeDispatcher _bridge = new();
    private Task? _initTask;
    private bool _initialized;
    private string? _shellTempHtmlPath;
    private bool _documentReady;
    private TaskCompletionSource<bool> _documentReadyTcs = CreateCompletedDocumentReadyTcs();
    private int _navigationGeneration;
    private int _renderGeneration;
    private readonly SemaphoreSlim _renderOperationGate = new(1, 1);
    private readonly object _renderBarrierGate = new();
    private int _renderBarrierGeneration;
    private TaskCompletionSource<bool> _renderBarrier = CreateCompletedRenderBarrier();
    private IReadOnlyList<ChatMessageViewModel> _pendingMessages = Array.Empty<ChatMessageViewModel>();
    private bool _pendingShowToolCalls;
    private IReadOnlyList<ChatMessage>? _pendingActivitySourceMessages;
    private Athlon.Agent.Core.Plan.PlanRun? _pendingPlanRun;
    private string? _pendingSessionId;

    /// <summary>
    /// Pending reply to a Phase-4 <c>switchSession</c> probe: set while the timeline is asked to
    /// swap a session's rendered DOM back in, cleared when the page answers
    /// <c>snapshotRestored</c> / <c>snapshotMiss</c>. A timeout falls back to the normal replay,
    /// which stays authoritative.
    /// </summary>
    private TaskCompletionSource<bool>? _pendingSnapshotSwitch;

    private static readonly TimeSpan SnapshotSwitchTimeout = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// How long a wanted render may stay unrendered before it is reported as dropped. Long enough
    /// that a normally-scheduled retry settles first, short enough to catch a stall within the same
    /// user action rather than minutes later.
    /// </summary>
    private static readonly TimeSpan OrphanWatchDelay = TimeSpan.FromMilliseconds(1500);
    private ChatReplaySnapshotCache? _pendingReplayCache;
    private bool _needsRender;
    private bool _renderRetryScheduled;
    private bool _renderInProgress;
    private bool _renderQueuedWhileInProgress;
    private int _themeApplyGeneration;
    private int _i18nApplyGeneration;
    private readonly AssistantMarkdownCoalesceGate _assistantMarkdownCoalesce = new();
    private readonly AssistantMarkdownCoalesceGate _assistantStreamTextCoalesce = new();
    private AssistantMarkdownQueueItem? _queuedAssistantMarkdown;
    private AssistantStreamTextQueueItem? _queuedAssistantStreamText;

    public WebChatView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        SizeChanged += OnSizeChanged;
    }

    public event EventHandler<string>? InitializationFailed;
    public event EventHandler<string>? ScriptExecutionFailed;
    public event EventHandler? OlderMessagesRequested;
    public event EventHandler<string>? ForkChatRequested;

    public event EventHandler<string>? DeleteChatRequested;

    public event EventHandler<string>? ExpandCompactionRequested;
    public event EventHandler<ReportDownloadRequest>? ReportDownloadRequested;
    public event EventHandler<string>? ExternalLinkRequested;
    /// <summary>Deep link from chat markdown, e.g. <c>athlon://team-trace?taskId=…</c>.</summary>
    public event EventHandler<string>? TeamTraceLinkRequested;
    public event EventHandler<ToolApprovalDecisionEventArgs>? ToolApprovalDecisionReceived;
    public event EventHandler<SubAgentStopRequestedEventArgs>? SubAgentStopRequested;
    public event EventHandler<ToolDetailRequestEventArgs>? ToolDetailRequested;
    public event EventHandler? PlanBuildRequested;
    public event EventHandler? PlanReviseRequested;
    public event EventHandler<ReviewFilesRequestedEventArgs>? ReviewFilesRequested;
    /// <summary>Legacy timeline clarify submit; prefer <c>composer.questionSubmit</c> RPC.</summary>
    public event EventHandler<PlanClarifySubmitEventArgs>? PlanClarifySubmitRequested;
    public event EventHandler? ShellReady;

    /// <summary>
    /// Raised when the React shell reports a committed paint frame (<c>shellPainted</c>).
    /// Prefer this over <see cref="ShellReady"/> for startup maximize.
    /// </summary>
    public event EventHandler? ShellPainted;

    public WebBridgeDispatcher Bridge => _bridge;

    public string ShellViewMode { get; set; } = "shell";

    /// <summary>
    /// When false, page-message handlers and the replay pipeline stay idle. Workspace hosts set this
    /// so they only carry bridge RPC (<see cref="IReactShellHost"/>), not <see cref="IChatTimelineSurface"/>.
    /// </summary>
    public bool EnableTimeline { get; set; } = true;

    public bool IsShellInitialized => _initialized;

    UIElement IReactShellHost.PlacementTarget => this;

    /// <summary>
    /// Tiny size twitch forces WPF/WebView2 to re-composite after WindowStyle=None
    /// maximize/restore. Twitches the WebView itself so it works while Maximized.
    /// </summary>
    public void NudgeComposition()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(NudgeComposition);
            return;
        }

        if (ChatWebView is null)
        {
            return;
        }

        var width = ChatWebView.ActualWidth;
        if (width <= 1)
        {
            return;
        }

        ChatWebView.Width = width + 1;
        ChatWebView.UpdateLayout();
        ChatWebView.ClearValue(WidthProperty);
        ChatWebView.UpdateLayout();
    }

    /// <summary>
    /// Moves Win32/WPF keyboard focus into the hosted WebView2.
    ///
    /// Focusing an element inside the page with JS only changes DOM focus. When the request came
    /// from a native WPF surface (the workspace Computer Use switch), keyboard focus stayed on that
    /// WPF control, so the chat composer looked ready but typed nothing. Re-assert once more at
    /// Input priority because a closing Popup (the add-tab menu) hands focus back to its placement
    /// target after the command has already run.
    /// </summary>
    public void FocusShell()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(FocusShell);
            return;
        }

        FocusShellCore();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusShellCore);
    }

    private void FocusShellCore()
    {
        if (!IsVisible || ChatWebView is null)
        {
            return;
        }

        if (!ChatWebView.Focus())
        {
            _ = Keyboard.Focus(ChatWebView);
        }
    }

    public Task PostRawJsonAsync(string json)
    {
        if (!_initialized)
        {
            return Task.CompletedTask;
        }

        return PostToPageAsync(json);
    }

    public Task PostStatePatchAsync(string topic, long version, object state)
    {
        if (!_initialized)
        {
            return Task.CompletedTask;
        }

        return PostToPageAsync(WebBridgeDispatcher.SerializeStatePatch(topic, version, state));
    }

    public Task PostHostEventAsync(string eventName, object? payload = null)
    {
        if (!_initialized)
        {
            return Task.CompletedTask;
        }

        return PostToPageAsync(WebBridgeDispatcher.SerializeHostEvent(eventName, payload));
    }

    /// <summary>
    /// Read-aloud orchestration, assigned by the window once services are resolved. Null leaves the
    /// timeline's play button inert (the button is also hidden when TTS is disabled).
    /// </summary>
    public ChatTtsController? TtsController { get; set; }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        AppCultureManager.CultureChanged -= OnAppCultureChanged;
        // Leaving the chat page must silence any in-flight utterance; the WebView may be recreated.
        TtsController?.Stop();
        TryDeleteShellTempHtml();
    }

    private void TryDeleteShellTempHtml()
    {
        var path = _shellTempHtmlPath;
        _shellTempHtmlPath = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private void OnAppThemeChanged(object? sender, EventArgs e)
    {
        ApplyThemeBackground();
        _ = ApplyThemeStylesAsync();
    }

    private void OnAppCultureChanged(object? sender, EventArgs e)
    {
        _ = ApplyI18nAsync();
        if (!EnableTimeline)
        {
            return;
        }

        _needsRender = true;
        _ = RunRenderPipelineSafeAsync(StartRenderGeneration());
    }

    public async Task ApplyI18nAsync()
    {
        var generation = Interlocked.Increment(ref _i18nApplyGeneration);
        try
        {
            await EnsureReadyAsync().ConfigureAwait(true);
            if (!await WaitForDocumentReadyAsync().ConfigureAwait(true))
            {
                return;
            }

            if (generation != _i18nApplyGeneration)
            {
                return;
            }

            var script =
                "(function(){ if (typeof applyChatI18n !== 'function') return 'missing'; " +
                "try { " + _htmlBuilder.BuildI18nUpdateScript() + " return 'ok'; } catch (e) { return 'error'; } })();";
            await ChatWebView.CoreWebView2.ExecuteScriptAsync(script).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"WebChatView ApplyI18n failed: {ex.Message}");
        }
    }

    public async Task ApplyThemeStylesAsync()
    {
        var generation = Interlocked.Increment(ref _themeApplyGeneration);
        try
        {
            await EnsureReadyAsync().ConfigureAwait(true);
            if (!await WaitForDocumentReadyAsync().ConfigureAwait(true))
            {
                return;
            }

            if (generation != _themeApplyGeneration)
            {
                return;
            }

            var updateScript =
                "(function(){ if (typeof applyThemeUpdate !== 'function') return 'missing'; " +
                "if (!document.getElementById('chat-theme-tokens')) return 'legacy'; " +
                "try { " + _htmlBuilder.BuildThemeUpdateScript() + " return 'ok'; } catch (e) { return 'error'; } })();";
            var result = await ChatWebView.CoreWebView2.ExecuteScriptAsync(updateScript).ConfigureAwait(true);
            if (generation != _themeApplyGeneration)
            {
                return;
            }

            if (EnableTimeline && result is "\"missing\"" or "\"legacy\"" or "\"error\"")
            {
                _needsRender = true;
                await RunRenderPipelineSafeAsync(StartRenderGeneration()).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"WebChatView ApplyThemeStyles failed: {ex.Message}");
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppThemeManager.ThemeChanged -= OnAppThemeChanged;
        AppThemeManager.ThemeChanged += OnAppThemeChanged;
        AppCultureManager.CultureChanged -= OnAppCultureChanged;
        AppCultureManager.CultureChanged += OnAppCultureChanged;
        ApplyThemeBackground();
        _ = ApplyThemeStylesAsync();
        if (EnableTimeline)
        {
            _ = RunRenderPipelineSafeAsync(_renderGeneration);
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (!_initialized && CanLayoutInit())
            {
                _ = EnsureReadyAsync();
            }

            // Reported with needsRender because this is one of the few events that can rescue an
            // orphaned render; seeing it fire with needsRender=true is how we learn the rescue worked.
            ChatRenderTrace.Record("visibleChanged", $"now=True needsRender={_needsRender}");
            _ = RunRenderPipelineSafeAsync(_renderGeneration);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_initialized && CanLayoutInit())
        {
            // Init may have deferred until the host had a non-zero size.
            _ = EnsureReadyAsync();
        }

        if (_needsRender && CanRender())
        {
            ChatRenderTrace.Record(
                "sizeChangedRescue",
                $"w={ActualWidth:0.##} h={ActualHeight:0.##} gen={_renderGeneration}");
            _ = RunRenderPipelineSafeAsync(_renderGeneration);
        }
    }

    private bool CanLayoutInit() =>
        IsVisible && ActualWidth >= 1 && ActualHeight >= 1;

    private bool CanRender() =>
        EnableTimeline && CanLayoutInit();

    private int StartRenderGeneration()
    {
        var generation = Interlocked.Increment(ref _renderGeneration);
        lock (_renderBarrierGate)
        {
            // Release waiters from the superseded generation; they will observe
            // the generation mismatch and discard their stale operation.
            _renderBarrier.TrySetResult(false);
            _renderBarrierGeneration = generation;
            _renderBarrier = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return generation;
    }

    private async Task<bool> WaitForRenderGenerationAsync(int generation)
    {
        Task<bool> barrier;
        lock (_renderBarrierGate)
        {
            if (_renderBarrierGeneration != generation)
            {
                // The generation was superseded before we even started waiting. The discarded side
                // used to vanish without a trace, which made "never rendered" and "rendered for a
                // stale generation" look identical.
                ChatRenderTrace.Record(
                    "barrierSuperseded",
                    $"want={generation} current={_renderBarrierGeneration}");
                return false;
            }

            barrier = _renderBarrier.Task;
        }

        var completed = await Task.WhenAny(barrier, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(true);
        if (!ReferenceEquals(completed, barrier))
        {
            // Was previously silent. A timeout here means the page never reported replayComplete,
            // so distinguishing it from "no render was ever attempted" is essential.
            ChatRenderTrace.Record(
                "barrierTimeout",
                $"gen={generation} doc={_documentReady} needsRender={_needsRender} inProgress={_renderInProgress}");
            return false;
        }

        var rendered = await barrier.ConfigureAwait(true);
        if (!rendered)
        {
            // Released as false: either an explicit supersede or a render that ran without painting.
            ChatRenderTrace.Record("barrierUnrendered", $"gen={generation}");
        }

        return rendered;
    }

    private void CompleteRenderGeneration(int generation, bool rendered)
    {
        lock (_renderBarrierGate)
        {
            if (_renderBarrierGeneration == generation)
            {
                _renderBarrier.TrySetResult(rendered);
            }
        }
    }

    private void ResetRenderBarrierForRetry(int generation)
    {
        lock (_renderBarrierGate)
        {
            if (_renderBarrierGeneration == generation && _renderBarrier.Task.IsCompleted)
            {
                _renderBarrier = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    private static TaskCompletionSource<bool> CreateCompletedRenderBarrier()
    {
        var barrier = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        barrier.SetResult(true);
        return barrier;
    }

    private static TaskCompletionSource<bool> CreateCompletedDocumentReadyTcs()
    {
        var tcs = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult(true);
        return tcs;
    }
}
