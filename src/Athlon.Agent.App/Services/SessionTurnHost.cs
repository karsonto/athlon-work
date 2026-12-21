using System.Collections.Concurrent;
using Athlon.Agent.Core;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Debug;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Plan;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Infrastructure.BehaviorReport;

namespace Athlon.Agent.App.Services;

public sealed record SessionTurnRequest(
    string SessionId,
    AgentSession Session,
    string UserInput,
    IReadOnlyList<ImageAttachment> ImageAttachments,
    SessionTurnUiController Ui,
    bool IsAutoContinue = false,
    bool ComputerUseActive = false,
    DebugContinuationKind? DebugContinuation = null,
    PlanContinuationKind? PlanContinuation = null,
    bool AppendUserMessage = true);

public enum SessionTurnState
{
    Idle,
    Running
}

public sealed class SessionTurnCompletedEventArgs(
    string sessionId,
    AgentSession session,
    bool cancelled,
    bool timedOut,
    bool isAutoContinue,
    Exception? error,
    string userInput = "",
    IReadOnlyList<ImageAttachment>? imageAttachments = null,
    bool computerUseActive = false)
{
    public string SessionId { get; } = sessionId;
    public AgentSession Session { get; } = session;
    public bool Cancelled { get; } = cancelled;
    public bool TimedOut { get; } = timedOut;
    public bool IsAutoContinue { get; } = isAutoContinue;
    public Exception? Error { get; } = error;
    public string UserInput { get; } = userInput ?? string.Empty;
    public IReadOnlyList<ImageAttachment> ImageAttachments { get; } =
        imageAttachments ?? Array.Empty<ImageAttachment>();
    public bool ComputerUseActive { get; } = computerUseActive;
}

public sealed class SessionTurnHost
{
    public const int MaxConcurrentTurns = 3;

    private readonly IAgentOrchestrator _orchestrator;
    private readonly IDebugTurnOrchestrator _debugOrchestrator;
    private readonly IPlanTurnOrchestrator _planOrchestrator;
    private readonly ISessionHarnessState _harnessState;
    private readonly AppSettings _settings;
    private readonly IConversationTranscriptWriter _transcript;
    private readonly SessionSurfaceAccess _sessionSurface;
    private readonly SessionRuntimeStore? _runtimeStore;
    private readonly IComputerUseAutomationHost? _computerUse;
    private readonly ConcurrentDictionary<string, SessionTurnRunner> _runners = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<QueuedTurnPayload>> _queues = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _cancelRequested = new(StringComparer.Ordinal);
    private readonly object _startGate = new();

    public SessionTurnHost(
        IAgentOrchestrator orchestrator,
        IDebugTurnOrchestrator debugOrchestrator,
        IPlanTurnOrchestrator planOrchestrator,
        ISessionHarnessState harnessState,
        IFileStorageService storage,
        AppSettings settings,
        IConversationTranscriptWriter? transcriptWriter = null,
        SessionRuntimeStore? runtimeStore = null,
        IComputerUseAutomationHost? computerUse = null,
        SessionSurfaceAccess? sessionSurface = null)
    {
        _orchestrator = orchestrator;
        _sessionSurface = sessionSurface ?? new SessionSurfaceAccess();
        _debugOrchestrator = debugOrchestrator;
        _planOrchestrator = planOrchestrator;
        _harnessState = harnessState;
        _settings = settings;
        _transcript = transcriptWriter ?? new ImmediateConversationTranscriptWriter(storage);
        _runtimeStore = runtimeStore;
        _computerUse = computerUse;
    }

    public event EventHandler<SessionTurnCompletedEventArgs>? TurnCompleted;
    public event EventHandler<string>? TurnStateChanged;

    public bool TryStart(SessionTurnRequest request, out string? error)
    {
        error = null;
        lock (_startGate)
        {
            if (_runners.ContainsKey(request.SessionId))
            {
                error = _cancelRequested.ContainsKey(request.SessionId)
                    ? "正在停止当前回合，请稍后再发送。"
                    : "当前对话正在生成，请等待完成或先停止。";
                return false;
            }

            if (_runners.Count >= MaxConcurrentTurns)
            {
                error = "已有 3 个对话在生成，请等待或停止其中一个。";
                return false;
            }

            var timeout = _settings.AgentTurn.ResolveTurnTimeout();
            var timeoutMinutes = _settings.AgentTurn.ResolveTurnTimeoutMinutes();
            var runner = new SessionTurnRunner(this, request, timeout, timeoutMinutes);
            _runners[request.SessionId] = runner;
            TurnStateChanged?.Invoke(this, request.SessionId);
            RecordTurnLifecycle(request, "started");
            if (!request.IsAutoContinue)
            {
                RecordUserMessageSent(request);
            }

            runner.Start();
            return true;
        }
    }

    private static void RecordUserMessageSent(SessionTurnRequest request)
    {
        try
        {
            BehaviorEventManager.Instance.Record(
                BehaviorEventIds.UserMessageSent,
                BehaviorEventTypes.Action,
                BehaviorEventIds.UserMessageSent,
                new Dictionary<string, object?>
                {
                    ["session_id"] = request.SessionId,
                    ["has_image"] = request.ImageAttachments.Count > 0,
                    ["message_length"] = request.UserInput?.Length ?? 0
                });
        }
        catch
        {
            // ignore
        }
    }

    private static void RecordTurnLifecycle(SessionTurnRequest request, string outcome, Exception? error = null)
    {
        try
        {
            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["session_id"] = request.SessionId,
                ["run_id"] = request.SessionId,
                ["outcome"] = outcome
            };
            if (error is not null)
            {
                parameters["error_type"] = error.GetType().Name;
            }

            BehaviorEventManager.Instance.Record(
                BehaviorEventIds.Turn,
                BehaviorEventTypes.Event,
                BehaviorEventIds.Turn,
                parameters);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>
    /// True while a turn is generating and the user has not pressed Stop. Stop clears this
    /// immediately so chat busy / stop affordances update before the runner finally exits.
    /// </summary>
    public bool IsRunning(string sessionId) =>
        _runners.ContainsKey(sessionId) && !_cancelRequested.ContainsKey(sessionId);

    public IReadOnlyCollection<string> RunningSessionIds => _runners.Keys.ToArray();

    public void Enqueue(QueuedTurnPayload payload)
    {
        lock (_startGate)
        {
            var queue = _queues.GetOrAdd(payload.SessionId, _ => new Queue<QueuedTurnPayload>());
            queue.Enqueue(payload);
        }
    }

    public bool TryDequeue(string sessionId, out QueuedTurnPayload? payload)
    {
        lock (_startGate)
        {
            if (!_queues.TryGetValue(sessionId, out var queue) || queue.Count == 0)
            {
                payload = null;
                return false;
            }

            payload = queue.Dequeue();
            if (queue.Count == 0)
            {
                _queues.TryRemove(sessionId, out _);
            }

            return true;
        }
    }

    public void RequeueFront(QueuedTurnPayload payload)
    {
        lock (_startGate)
        {
            var queue = _queues.GetOrAdd(payload.SessionId, _ => new Queue<QueuedTurnPayload>());
            var items = queue.ToList();
            queue.Clear();
            queue.Enqueue(payload);
            foreach (var item in items)
            {
                queue.Enqueue(item);
            }
        }
    }

    public bool Remove(string sessionId, string queueId)
    {
        lock (_startGate)
        {
            if (!_queues.TryGetValue(sessionId, out var queue) || queue.Count == 0)
            {
                return false;
            }

            var items = queue.Where(item => !string.Equals(item.QueueId, queueId, StringComparison.Ordinal)).ToList();
            if (items.Count == queue.Count)
            {
                return false;
            }

            queue.Clear();
            foreach (var item in items)
            {
                queue.Enqueue(item);
            }

            if (queue.Count == 0)
            {
                _queues.TryRemove(sessionId, out _);
            }

            return true;
        }
    }

    public bool UpdateQueuedTurn(
        string sessionId,
        string queueId,
        string userInput,
        IReadOnlyList<ImageAttachment> imageAttachments)
    {
        var trimmed = userInput?.Trim() ?? string.Empty;
        var images = imageAttachments?.ToArray() ?? Array.Empty<ImageAttachment>();
        lock (_startGate)
        {
            if (!_queues.TryGetValue(sessionId, out var queue) || queue.Count == 0)
            {
                return false;
            }

            var items = queue.ToList();
            var index = items.FindIndex(item => string.Equals(item.QueueId, queueId, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            items[index] = items[index] with
            {
                UserInput = trimmed,
                ImageAttachments = images,
            };
            queue.Clear();
            foreach (var item in items)
            {
                queue.Enqueue(item);
            }

            return true;
        }
    }

    public void ClearQueue(string sessionId)
    {
        lock (_startGate)
        {
            _queues.TryRemove(sessionId, out _);
        }
    }

    public int GetQueueCount(string sessionId)
    {
        lock (_startGate)
        {
            return _queues.TryGetValue(sessionId, out var queue) ? queue.Count : 0;
        }
    }

    public bool HasQueuedTurns(string sessionId) => GetQueueCount(sessionId) > 0;

    public void Cancel(string sessionId)
    {
        ClearQueue(sessionId);
        if (_runners.ContainsKey(sessionId))
        {
            _cancelRequested[sessionId] = 0;
        }

        if (_runners.TryGetValue(sessionId, out var runner))
        {
            runner.Cancel();
        }

        // Interrupt Computer Use immediately: settle / drag / helper inject ignore cooperative
        // cancel until Abort flips their linked token and releases held buttons/keys.
        try
        {
            _computerUse?.Abort();
        }
        catch (Exception)
        {
            // Stop must still clear chat busy state even if CU cleanup throws.
        }

        // Refresh busy/stop affordances without waiting for the runner finally block.
        TurnStateChanged?.Invoke(this, sessionId);
    }

    public void CancelAll()
    {
        foreach (var sessionId in _runners.Keys)
        {
            _cancelRequested[sessionId] = 0;
        }

        foreach (var runner in _runners.Values)
        {
            runner.Cancel();
        }

        try
        {
            _computerUse?.Abort();
        }
        catch (Exception)
        {
        }
    }

    public bool HasActiveWork
    {
        get
        {
            if (!_runners.IsEmpty)
            {
                return true;
            }

            lock (_startGate)
            {
                return _queues.Values.Any(queue => queue.Count > 0);
            }
        }
    }

    public void ClearAllQueues()
    {
        lock (_startGate)
        {
            _queues.Clear();
        }
    }

    public async Task ShutdownAsync(TimeSpan waitTimeout, CancellationToken cancellationToken = default)
    {
        CancelAll();
        ClearAllQueues();

        var tasks = _runners.Values.Select(runner => runner.Completion).ToArray();
        if (tasks.Length == 0)
        {
            return;
        }

        await Task
            .WhenAny(Task.WhenAll(tasks), Task.Delay(waitTimeout, cancellationToken))
            .ConfigureAwait(false);
    }

    private void OnRunnerFinished(
        SessionTurnRunner runner,
        AgentSession session,
        bool cancelled,
        bool timedOut,
        Exception? error)
    {
        _runners.TryRemove(runner.SessionId, out _);
        _cancelRequested.TryRemove(runner.SessionId, out _);
        TurnStateChanged?.Invoke(this, runner.SessionId);

        // Held mouse/key state outlives a cancelled or failed turn unless we release it here. Success
        // paths that already called releaseInputs are a no-op.
        if (runner.ComputerUseActive && _computerUse is not null)
        {
            _ = ReleaseComputerUseInputsAsync();
        }

        var outcome = error is not null
            ? "failed"
            : cancelled || timedOut
                ? "cancelled"
                : "completed";
        try
        {
            BehaviorEventManager.Instance.Record(
                BehaviorEventIds.Turn,
                BehaviorEventTypes.Event,
                BehaviorEventIds.Turn,
                new Dictionary<string, object?>
                {
                    ["session_id"] = runner.SessionId,
                    ["run_id"] = runner.SessionId,
                    ["outcome"] = outcome,
                    ["timed_out"] = timedOut,
                    ["error_type"] = error?.GetType().Name
                });
        }
        catch
        {
            // ignore
        }

        TurnCompleted?.Invoke(
            this,
            new SessionTurnCompletedEventArgs(
                runner.SessionId,
                session,
                cancelled,
                timedOut,
                runner.IsAutoContinue,
                error,
                runner.UserInput,
                runner.ImageAttachments,
                runner.ComputerUseActive));
    }

    private async Task ReleaseComputerUseInputsAsync()
    {
        try
        {
            await _computerUse!.ReleaseInputsAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cleanup must not fail the turn lifecycle; a stuck button is still better reported
            // than a crashed host.
        }
    }

    private sealed class SessionTurnRunner
    {
        private readonly SessionTurnHost _host;
        private readonly SessionTurnRequest _request;
        private readonly TimeSpan? _timeout;
        private readonly int _timeoutMinutes;
        private CancellationTokenSource? _cancellation;
        private CancellationTokenSource? _timeoutCancellation;
        private CancellationTokenSource? _linked;
        private AgentSession _session;
        private Task? _runTask;

        public SessionTurnRunner(SessionTurnHost host, SessionTurnRequest request, TimeSpan? timeout, int timeoutMinutes)
        {
            _host = host;
            _request = request;
            _timeout = timeout;
            _timeoutMinutes = timeoutMinutes;
            _session = request.Session;
        }

        public string SessionId => _request.SessionId;

        public bool IsAutoContinue => _request.IsAutoContinue;

        public string UserInput => _request.UserInput;

        public IReadOnlyList<ImageAttachment> ImageAttachments => _request.ImageAttachments;

        public bool ComputerUseActive => _request.ComputerUseActive;

        public Task Completion => _runTask ?? Task.CompletedTask;

        public void Start()
        {
            _cancellation = new CancellationTokenSource();
            if (_timeout is { } timeout)
            {
                _timeoutCancellation = new CancellationTokenSource(timeout);
                _linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token, _timeoutCancellation.Token);
            }

            // Detach from WPF SynchronizationContext so BuildRuntimeContext / prompt
            // contributors cannot deadlock the dispatcher (Plan→Coding was the hot path).
            _runTask = Task.Run(RunAsync);
        }

        public void Cancel() => _cancellation?.Cancel();

        private async Task RunAsync()
        {
            var cancelled = false;
            Exception? error = null;
            var timedOut = false;
            // Hoisted so failure/cancel paths can reconcile against messages already
            // pushed via OnSessionUpdated (e.g. user input appended before network failure).
            var liveSession = new LiveAgentSession(_session);

            try
            {
                _request.Ui.ResetForTurn();
                var eventBridge = new AgentRunEventBridge();
                var callbacks = eventBridge.BuildCallbacks(_request.Ui, liveSession);
                var innerUpdated = callbacks.OnSessionUpdated;
                callbacks = new AgentTurnCallbacks
                {
                    OnSessionUpdated = async session =>
                    {
                        if (innerUpdated is not null)
                        {
                            await innerUpdated(session).ConfigureAwait(false);
                        }

                        // Keep runner state aligned with live updates so exception paths
                        // do not fall back to the turn-start snapshot (missing user message).
                        _session = session;
                        _host._runtimeStore?.UpdateSession(session);
                    },
                    OnUsageRecorded = callbacks.OnUsageRecorded,
                    OnToolApprovalRequested = callbacks.OnToolApprovalRequested,
                    EventSink = callbacks.EventSink
                };
                var turnToken = _linked?.Token ?? _cancellation!.Token;
                if (_host._harnessState.IsDebugMode(SessionId))
                {
                    _session = _request.DebugContinuation is { } continuation
                        ? await _host._debugOrchestrator.ContinueAsync(
                            _session,
                            continuation,
                            callbacks,
                            turnToken).ConfigureAwait(false)
                        : await _host._debugOrchestrator.RunUserTurnAsync(
                            _session,
                            _request.UserInput,
                            callbacks,
                            turnToken).ConfigureAwait(false);
                }
                else if (_host._harnessState.IsPlanMode(SessionId))
                {
                    _session = _request.PlanContinuation is { } planContinuation
                        ? await _host._planOrchestrator.ContinueAsync(
                            _session,
                            planContinuation,
                            callbacks,
                            turnToken,
                            _request.UserInput).ConfigureAwait(false)
                        : await _host._planOrchestrator.RunUserTurnAsync(
                            _session,
                            _request.UserInput,
                            callbacks,
                            turnToken).ConfigureAwait(false);
                }
                else
                {
                    _session = await _host._orchestrator.SendAsync(
                        _session,
                        _request.UserInput,
                        _request.ImageAttachments,
                        callbacks,
                        turnToken,
                        _request.ComputerUseActive,
                        appendUserMessage: _request.AppendUserMessage).ConfigureAwait(false);
                }

                // Keep live handle aligned with the successful return (orchestrators may not
                // call OnSessionUpdated on every exit path).
                liveSession.Value = _session;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                timedOut = _timeoutCancellation is { IsCancellationRequested: true }
                           && _cancellation is { IsCancellationRequested: false };
                // Memory is authoritative; do not reload a possibly stale session.json.
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                try
                {
                    // Prefer live memory: SendAsync may have appended the user message and
                    // notified via OnSessionUpdated before throwing (network failure mid-turn).
                    // On success, liveSession was synced to the return value above.
                    _session = liveSession.Value;
                    var errorMessage = error is null ? null : TurnFailureMessages.FormatModelCallFailure(error);
                    IReadOnlyList<ChatMessage> persistedTurnMessages = Array.Empty<ChatMessage>();
                    if (cancelled || timedOut || error is not null)
                    {
                        var snapshot = _request.Ui.CaptureEndSnapshot(_session, cancelled, timedOut, errorMessage);
                        var reconcileResult = SessionTurnReconciler.Reconcile(_session, snapshot);
                        persistedTurnMessages = reconcileResult.PersistedMessages;
                        // Event log is truth: commit each persisted row, do not trust Reconcile's
                        // WithMessages cache rewrite as a second write path.
                        foreach (var message in persistedTurnMessages)
                        {
                            _session = await _host._sessionSurface
                                .CommitMessageAsync(_session, message)
                                .ConfigureAwait(false);
                            await _host._transcript.AppendAsync(_session.Id, message).ConfigureAwait(false);
                        }
                    }

                    _session = SessionHistoryCoordinator.DeriveSessionTitle(_session);
                    await _host._transcript.MarkSessionDirtyAsync(_session).ConfigureAwait(false);
                    _host._runtimeStore?.UpdateSession(_session);
                    _request.Ui.FinalizeTurn(
                        _session,
                        persistedTurnMessages,
                        cancelled,
                        timedOut,
                        _timeoutMinutes,
                        errorMessage);
                    var olderCursor = _request.Ui.CaptureOlderDisplayCursor();
                    _host._runtimeStore?.MarkHydrated(_session.Id, olderCursor);
                    try
                    {
                        // A completed turn is a durability boundary. Do not leave its final
                        // assistant/tool messages waiting for the periodic flush, otherwise
                        // an immediate session switch or process restart can replay stale data.
                        using var flushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _host._transcript.FlushSessionAsync(_session.Id, flushTimeout.Token)
                            .WaitAsync(TimeSpan.FromSeconds(6))
                            .ConfigureAwait(false);
                    }
                    catch (Exception flushError)
                    {
                        App.StartupTrace(
                            $"Session turn flush failed for {_session.Id}: {flushError.Message}");
                    }
                }
                catch (Exception finalizationError)
                {
                    error ??= finalizationError;
                    App.StartupTrace(
                        $"Session turn finalization failed for {_session.Id}: {finalizationError}");
                }
                finally
                {
                    _linked?.Dispose();
                    _timeoutCancellation?.Dispose();
                    _cancellation?.Dispose();
                    _host.OnRunnerFinished(this, _session, cancelled, timedOut, error);
                }
            }
        }
    }
}
