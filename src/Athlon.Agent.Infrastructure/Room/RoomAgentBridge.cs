using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Core.Debug;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Plan;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.RuntimeDiagnostics;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.Terminal;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Ssh;
using Athlon.Agent.Infrastructure.Teams;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Athlon.Agent.Infrastructure.Room;

public sealed class RoomAgentBridge : IAsyncDisposable
{
    private readonly RoomStore _store;
    private readonly AthlonRoomServer _server;
    private readonly RoomAgentProfileStore _profileStore;
    private readonly RoomAgentSessionStore _sessionStore;
    private readonly RoomParticipationStore _participationStore;
    private readonly RoomParticipationRouter _participationRouter;
    private readonly RoomMemoryStore _memoryStore;
    private readonly RoomIdleSummarizeScheduler _idleSummarizeScheduler;
    private readonly IAgentRuntime _runtime;
    private readonly IServiceProvider _services;
    private readonly IActiveWorkspaceContext _workspaceContext;
    private readonly IRoomSandboxBackendResolver _sandboxResolver;
    private readonly IAppPathProvider _paths;
    private readonly AppSettings _settings;
    private readonly SshWorkspaceConnectionService _sshConnection;
    private readonly SessionSurfaceAccess _sessionSurface;
    private readonly ILogger<RoomAgentBridge> _logger;
    private readonly ConcurrentDictionary<string, byte> _attachedRooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _roomGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _runCtsByRoom =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IDisposable> _subscriptions = new(StringComparer.OrdinalIgnoreCase);

    public RoomAgentBridge(
        RoomStore store,
        AthlonRoomServer server,
        RoomAgentProfileStore profileStore,
        RoomAgentSessionStore sessionStore,
        RoomParticipationStore participationStore,
        RoomParticipationRouter participationRouter,
        RoomMemoryStore memoryStore,
        RoomIdleSummarizeScheduler idleSummarizeScheduler,
        IAgentRuntime runtime,
        IServiceProvider services,
        IActiveWorkspaceContext workspaceContext,
        IRoomSandboxBackendResolver sandboxResolver,
        IAppPathProvider paths,
        AppSettings settings,
        SshWorkspaceConnectionService sshConnection,
        ILogger<RoomAgentBridge> logger,
        SessionSurfaceAccess? sessionSurface = null)
    {
        _store = store;
        _server = server;
        _profileStore = profileStore;
        _sessionStore = sessionStore;
        _participationStore = participationStore;
        _participationRouter = participationRouter;
        _memoryStore = memoryStore;
        _idleSummarizeScheduler = idleSummarizeScheduler;
        _runtime = runtime;
        _services = services;
        _workspaceContext = workspaceContext;
        _sandboxResolver = sandboxResolver;
        _paths = paths;
        _settings = settings;
        _sshConnection = sshConnection;
        _sessionSurface = sessionSurface ?? new SessionSurfaceAccess();
        _logger = logger;
        _participationRouter.SetDecisionHandler(HandleParticipationDecisionAsync);
        _idleSummarizeScheduler.SetHandler(HandleParticipationDecisionAsync);
        _server.SetRoomLifecycleHooks(AttachRoom, DetachRoom);
        _server.SetAgentStopHandler(TryStop);
        // Cover rooms already active before this singleton was constructed (DI order / restart).
        AttachToActiveRoom();
    }

    /// <summary>Cancel the in-flight @agent turn for a room (host-only API). Returns false if idle.</summary>
    public bool TryStop(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return false;
        }

        if (!_runCtsByRoom.TryGetValue(roomId, out var cts))
        {
            return false;
        }

        try
        {
            if (cts.IsCancellationRequested)
            {
                return true;
            }

            cts.Cancel();
            _logger.LogInformation("Room agent stop requested for {RoomId}", roomId);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public void AttachToActiveRoom()
    {
        foreach (var roomId in _server.ActiveRoomIds)
        {
            AttachRoom(roomId);
        }
    }

    public void AttachRoom(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return;
        }

        if (!_attachedRooms.TryAdd(roomId, 0))
        {
            return;
        }

        try
        {
            var sub = _store.SubscribeEvents(roomId, ev =>
            {
                if (ev.Kind != RoomStoreEventKind.Message)
                {
                    return;
                }

                // Idle summarize arms only on human chatter (not agent bubbles).
                _idleSummarizeScheduler.NotifyHumanMessage(roomId, ev.Message);
                _participationRouter.Enqueue(roomId, ev.Message);
            });
            _subscriptions[roomId] = sub;
            _logger.LogInformation("RoomAgentBridge attached to room {RoomId}", roomId);
        }
        catch (Exception ex)
        {
            _attachedRooms.TryRemove(roomId, out _);
            _logger.LogWarning(ex, "RoomAgentBridge failed to attach to room {RoomId}", roomId);
            throw;
        }
    }

    public void DetachRoom(string roomId)
    {
        if (_subscriptions.TryRemove(roomId, out var sub))
        {
            sub.Dispose();
        }

        _participationRouter.CancelRoom(roomId);
        _idleSummarizeScheduler.CancelRoom(roomId);
        _attachedRooms.TryRemove(roomId, out _);
        try
        {
            _store.PublishAgentTyping(roomId, typing: false);
        }
        catch
        {
            // ignore
        }

        _ = Task.Run(async () =>
        {
            foreach (var backend in new[] { _sandboxResolver.LocalDocker, _sandboxResolver.Cloud })
            {
                try
                {
                    await backend.DisposeRoomAsync(roomId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to dispose sandbox for room {RoomId}", roomId);
                }
            }
        });
        _logger.LogInformation("RoomAgentBridge detached from room {RoomId}", roomId);
    }

    public void DetachAll()
    {
        foreach (var key in _subscriptions.Keys.ToArray())
        {
            DetachRoom(key);
        }
    }

    public async ValueTask DisposeAsync()
    {
        DetachAll();
        await _participationRouter.DisposeAsync().ConfigureAwait(false);
        await _idleSummarizeScheduler.DisposeAsync().ConfigureAwait(false);
        foreach (var gate in _roomGates.Values)
        {
            gate.Dispose();
        }

        _roomGates.Clear();
        if (_sandboxResolver.LocalDocker is IAsyncDisposable localDisposable)
        {
            await localDisposable.DisposeAsync().ConfigureAwait(false);
        }

        if (_sandboxResolver.Cloud is IAsyncDisposable cloudDisposable)
        {
            await cloudDisposable.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleParticipationDecisionAsync(
        string roomId,
        RoomParticipationDecision decision,
        CancellationToken cancellationToken)
    {
        // Keep session context warm even when silent.
        if (decision.Action == RoomParticipationActions.Silence)
        {
            try
            {
                _memoryStore.TouchMember(
                    roomId,
                    decision.Trigger.SenderId,
                    decision.Trigger.DisplayName,
                    decision.Trigger.CreatedAt);
                await SyncRoomHistoryOnlyAsync(roomId, decision.Trigger.Id, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Room silence sync failed for {RoomId}", roomId);
            }

            return;
        }

        var gate = _roomGates.GetOrAdd(roomId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runCtsByRoom[roomId] = cts;
        SetTyping(roomId, true);
        try
        {
            if (decision.DelayMs > 0)
            {
                await Task.Delay(decision.DelayMs, cts.Token).ConfigureAwait(false);
            }

            await RunAgentTurnAsync(roomId, decision, cts.Token).ConfigureAwait(false);
            _participationRouter.MarkAgentSpoke(roomId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Room agent turn cancelled for {RoomId}", roomId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Room agent turn failed for {RoomId}", roomId);
            try
            {
                _store.AppendMessage(roomId, new RoomMessage
                {
                    SenderId = RoomAgentIds.SenderId,
                    DisplayName = RoomAgentIds.DisplayName,
                    Kind = "agent",
                    Text = "抱歉，处理失败：" + ex.Message,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
            catch
            {
                // ignore
            }
        }
        finally
        {
            SetTyping(roomId, false);
            _runCtsByRoom.TryRemove(roomId, out _);
            cts.Dispose();
            gate.Release();
        }
    }

    private void SetTyping(string roomId, bool typing)
    {
        try
        {
            _store.PublishAgentTyping(roomId, typing);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to publish agent typing for {RoomId}", roomId);
        }
    }

    private async Task SyncRoomHistoryOnlyAsync(
        string roomId,
        string? excludeMessageId,
        CancellationToken cancellationToken)
    {
        var session = await _sessionStore
            .LoadOrCreateAsync(roomId, $"Room {roomId}", cancellationToken)
            .ConfigureAwait(false);
        var syncState = await _sessionStore.LoadSyncStateAsync(roomId, cancellationToken).ConfigureAwait(false);
        session = await SyncRoomChatIntoSessionAsync(session, syncState, roomId, excludeMessageId, cancellationToken)
            .ConfigureAwait(false);
        await _sessionStore.SaveAsync(roomId, session, cancellationToken).ConfigureAwait(false);
        await _sessionStore.SaveSyncStateAsync(roomId, syncState, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunAgentTurnAsync(
        string roomId,
        RoomParticipationDecision decision,
        CancellationToken cancellationToken)
    {
        var trigger = decision.Trigger;
        var taskText = decision.TaskText;
        var enableTools = decision.EnableTools
            && decision.Action == RoomParticipationActions.FullAgentTurn;
        var profile = _profileStore.GetOrCreate(roomId);
        var placeholder = _store.AppendMessage(roomId, new RoomMessage
        {
            SenderId = RoomAgentIds.SenderId,
            DisplayName = RoomAgentIds.DisplayName,
            Kind = "agent",
            Text = "…",
            CreatedAt = DateTimeOffset.UtcNow
        });

        var prompt = BuildUserPrompt(trigger, taskText, decision.ReplyStyle, decision.Reason);

        var room = _store.GetRoom(roomId);
        var binding = RoomWorkspaceBinding.Resolve(_settings, room);
        var workspaceRoot = binding.Root ?? string.Empty;
        var workspaceId = binding.Id;
        // Persist across @agent mentions so CompactionTurnMiddleware can compact like Chat.
        var session = await _sessionStore
            .LoadOrCreateAsync(roomId, $"Room {roomId}", cancellationToken)
            .ConfigureAwait(false);
        session = session.WithWorkspace(
            string.IsNullOrWhiteSpace(workspaceRoot) ? null : workspaceRoot,
            workspaceId);
        if (!string.IsNullOrWhiteSpace(profile.ModelNameOverride))
        {
            session = session with { ModelName = profile.ModelNameOverride };
        }

        // Mirror all room chatter into the agent transcript (agent bubbles skipped — already from SendAsync).
        var syncState = await _sessionStore.LoadSyncStateAsync(roomId, cancellationToken).ConfigureAwait(false);
        session = await SyncRoomChatIntoSessionAsync(
                session,
                syncState,
                roomId,
                excludeMessageId: trigger.Id,
                cancellationToken)
            .ConfigureAwait(false);
        await _sessionStore.SaveAsync(roomId, session, cancellationToken).ConfigureAwait(false);
        await _sessionStore.SaveSyncStateAsync(roomId, syncState, cancellationToken).ConfigureAwait(false);

        var workspaceKind = WorkspaceSessionResolver.ResolveKind(session, _settings);
        if (workspaceKind == WorkspaceKind.Ssh)
        {
            try
            {
                await _sshConnection.SyncAsync(session, _settings, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "SSH sync failed for room {RoomId}", roomId);
                _store.UpdateMessageText(
                    roomId,
                    placeholder.Id,
                    "无法连接远程工作区（SSH）。请检查主应用中该工作区的主机与凭据配置后重试。\n\n" + ex.Message);
                return;
            }
        }

        // Selecting Skills in room settings auto-attaches load_skill_through_path.
        // Light chat replies run without tools so Lingshu stays conversational.
        var allowList = enableTools
            ? RoomAgentProfileStore.ResolveToolAllowList(profile)
            : Array.Empty<string>();

        var runtimeMode = RoomAgentRuntimeModes.Normalize(room?.AgentRuntimeMode);
        var useContainerPaths = RoomAgentRuntimeModes.IsCloudSandbox(runtimeMode);
        var hostWorkspaceRoot = workspaceRoot;
        RoomSandboxPathMap? pathMap = null;
        IRoomSandboxBackend? sandboxBackend = null;
        if (enableTools && RoomAgentRuntimeModes.IsSandbox(runtimeMode))
        {
            if (binding.IsSsh)
            {
                throw new InvalidOperationException(
                    "SSH 远程工作区不支持 Docker / 云沙箱，请在房间设置中改为「本地运行」。");
            }

            if (string.IsNullOrWhiteSpace(hostWorkspaceRoot))
            {
                throw new InvalidOperationException(
                    useContainerPaths
                        ? "云沙箱模式需要先在房间设置中配置本机工作区（将同步至云端）。"
                        : "Sandbox 模式需要先在房间设置中配置本机工作区。");
            }

            sandboxBackend = _sandboxResolver.Resolve(runtimeMode)
                ?? throw new InvalidOperationException("沙箱后端不可用。");

            if (useContainerPaths)
            {
                _store.UpdateMessageText(roomId, placeholder.Id, "正在准备云沙箱…");
            }

            await sandboxBackend
                .EnsureRoomSessionAsync(
                    roomId,
                    hostWorkspaceRoot,
                    _paths.SkillsPath,
                    profile.SkillNames,
                    cancellationToken)
                .ConfigureAwait(false);

            if (useContainerPaths)
            {
                // Model-facing paths are container-native; no host↔container remap in tools.
                workspaceRoot = RoomSandboxPathMap.ContainerWorkspaceRoot;
                workspaceKind = WorkspaceKind.Container;
                session = session.WithWorkspace(workspaceRoot, workspaceId);
            }
            else
            {
                pathMap = new RoomSandboxPathMap(hostWorkspaceRoot, _paths.SkillsPath);
            }
        }

        var hostTools = enableTools ? _services.GetServices<IAgentTool>() : Array.Empty<IAgentTool>();
        IEnumerable<IAgentTool> localTools = hostTools;
        if (enableTools && sandboxBackend is not null && (pathMap is not null || useContainerPaths))
        {
            var workspaceGuardForTools = _services.GetRequiredService<WorkspaceGuard>();
            var dockerTools = RoomDockerToolFactory.Create(
                sandboxBackend,
                workspaceGuardForTools,
                _settings,
                _services.GetRequiredService<ISkillRuntime>(),
                _services.GetRequiredService<Athlon.Agent.Skills.IAgentSkillCatalog>(),
                _paths);
            localTools = hostTools
                .Where(t => !RoomDockerToolFactory.ReplacedToolNames.Contains(t.Definition.Name))
                .Concat(dockerTools);
        }

        var mcpRegistry = _services.GetRequiredService<IMcpRegistry>();
        var activeSessionContext = _services.GetRequiredService<IActiveAgentSessionContext>();
        var sessionKnowledgeState = _services.GetRequiredService<ISessionKnowledgeState>();
        var sessionHarnessState = _services.GetRequiredService<ISessionHarnessState>();
        var runContextAccessor = _services.GetRequiredService<IAgentRunContextAccessor>();
        var debugPhaseAccessor = _services.GetRequiredService<IDebugPhaseAccessor>();
        var planPhaseAccessor = _services.GetRequiredService<IPlanPhaseAccessor>();
        var workspaceGuard = _services.GetRequiredService<WorkspaceGuard>();
        var browserWorkspaceState = _services.GetRequiredService<IBrowserWorkspaceState>();
        var terminalWorkspaceState = _services.GetRequiredService<ITerminalWorkspaceState>();
        var promptOrchestrator = _services.GetRequiredService<ISystemPromptOrchestrator>();
        var logger = _services.GetRequiredService<IAppLogger>();

        var router = new ProfileToolRouter(
            allowList,
            isLeader: false,
            localTools,
            mcpRegistry,
            _settings,
            activeSessionContext,
            sessionKnowledgeState,
            sessionHarnessState,
            runContextAccessor,
            debugPhaseAccessor,
            planPhaseAccessor,
            workspaceGuard,
            browserWorkspaceState,
            terminalWorkspaceState,
            runtimeDiagnosticEventSink: _services.GetService<IRuntimeDiagnosticEventSink>(),
            logger: logger);

        var ignorePatterns = WorkspaceSessionResolver.ResolveIgnorePatterns(session, _settings);
        var parent = AgentRunContext.CreateRoot(
            session,
            IdGen.NewId(),
            router,
            promptOrchestrator,
            ignorePatterns,
            workspaceKind);

        var participation = _participationStore.GetOrCreate(roomId);
        var memory = _memoryStore.GetOrCreate(roomId);
        _memoryStore.TouchMember(roomId, trigger.SenderId, trigger.DisplayName, trigger.CreatedAt);
        var completePrompt = BuildSystemPrompt(
            profile,
            workspaceRoot,
            workspaceKind,
            roomId,
            decision.ReplyStyle,
            enableTools,
            decision.MaxReplyChars,
            participation.AllowHumor,
            memory);
        var member = parent.CreateTeamMember(
            session.Id,
            teamTaskId: "room-" + roomId,
            profileId: profile.Id,
            memberRouter: router,
            memberPrompt: promptOrchestrator,
            role: profile.Name,
            loopOptions: null,
            workspaceRoot: workspaceRoot,
            ignorePatterns: ignorePatterns,
            completeSystemPrompt: completePrompt,
            teamId: "room",
            isLeader: false,
            suppressToolUse: !enableTools);

        var profileOptions = new AgentProfileTurnOptions(
            ProfileId: profile.Id,
            ModelNameOverride: profile.ModelNameOverride,
            MaxModelToolRounds: enableTools ? profile.MaxModelToolRounds : 1,
            SkillNames: enableTools ? profile.SkillNames : Array.Empty<string>(),
            McpServerNames: enableTools ? profile.McpServerNames : Array.Empty<string>(),
            ToolAllowList: allowList,
            KnowledgeModuleIds: profile.KnowledgeModuleIds,
            IsLeader: false,
            TeamTaskId: "room-" + roomId,
            RootSessionId: session.Id,
            ReasoningEffort: string.IsNullOrWhiteSpace(profile.ReasoningEffort)
                ? null
                : profile.ReasoningEffort.Trim());

        var streamed = new StringBuilder();
        var lastFlush = 0L;
        var messageId = placeholder.Id;
        var toolNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toolArgs = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
        var lastArgsPublish = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var reasoning = new StringBuilder();
        var lastReasoningPublish = 0L;
        var reasoningStepId = "reasoning:" + messageId;
        // Tool timeline is host-only for full agent turns; Thought always publishes so the
        // chat pane can separate thinking from the answer bubble.
        var publishToolTraces = enableTools
            && decision.Action == RoomParticipationActions.FullAgentTurn;

        void PublishTrace(
            string type,
            string? toolCallId = null,
            string? toolName = null,
            string? summary = null,
            string? id = null)
        {
            var isReasoning = string.Equals(type, "reasoning", StringComparison.OrdinalIgnoreCase);
            if (!isReasoning && !publishToolTraces)
            {
                return;
            }

            try
            {
                _store.PublishTrace(roomId, new RoomAgentTraceEvent
                {
                    Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id!,
                    MessageId = messageId,
                    Type = type,
                    ToolCallId = toolCallId,
                    ToolName = toolName,
                    Summary = TruncateTrace(summary)
                });
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to publish room agent trace.");
            }
        }

        void FlushReasoning(bool force)
        {
            if (reasoning.Length == 0)
            {
                return;
            }

            var now = Environment.TickCount64;
            if (!force && now - lastReasoningPublish < 120)
            {
                return;
            }

            lastReasoningPublish = now;
            PublishTrace("reasoning", summary: reasoning.ToString(), id: reasoningStepId);
        }

        void FlushText(bool force, bool resolveMentions = false)
        {
            var now = Environment.TickCount64;
            if (!force && now - lastFlush < 120)
            {
                return;
            }

            lastFlush = now;
            var text = streamed.ToString();
            if (!enableTools)
            {
                text = RoomLightReplyTextSanitizer.StripLeakedToolCalls(text);
            }

            if (resolveMentions)
            {
                var mentioned = RoomMentionResolver.Resolve(text, _server.GetPresenceMemberTuples(roomId));
                _store.UpdateMessageContent(roomId, messageId, text, mentioned);
            }
            else
            {
                _store.UpdateMessageText(roomId, messageId, text);
            }
        }

        PublishTrace(
            "run_started",
            summary: RoomAgentRuntimeModes.IsCloudSandbox(runtimeMode) ? "云沙箱已就绪" : "开始处理");

        // Room MCP allow-list is independent of Chat Enabled; temporarily connect selected servers.
        var roomMcpSelected = enableTools
            ? profile.McpServerNames?
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? []
            : [];
        var appliedRoomMcpOverlay = false;
        if (roomMcpSelected.Length > 0)
        {
            await mcpRegistry
                .RefreshAsync(BuildRoomMcpRefreshList(_settings.McpServers, roomMcpSelected), cancellationToken)
                .ConfigureAwait(false);
            appliedRoomMcpOverlay = true;
        }

        using var roomScope = RoomAgentTurnScope.Enter(
            new RoomAgentTurnOptions(
                roomId,
                runtimeMode,
                pathMap,
                HostWorkspaceRoot: string.IsNullOrWhiteSpace(hostWorkspaceRoot) ? null : hostWorkspaceRoot,
                UseContainerPaths: useContainerPaths));
        using var profileScope = AgentProfileTurnScope.Enter(profileOptions);
        using var runScope = runContextAccessor.Push(member);

        var lastPersistMs = 0L;
        async Task PersistSessionAsync(AgentSession updated, CancellationToken ct)
        {
            session = updated;
            try
            {
                await _sessionStore.SaveAsync(roomId, session, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to persist room agent session for {RoomId}", roomId);
            }
        }

        try
        {
            var imageAttachments = BuildImageAttachments(roomId, trigger);
            var result = await _runtime.SendAsync(
                session,
                prompt,
                imageAttachments: imageAttachments,
                callbacks: new AgentTurnCallbacks
                {
                    OnSessionUpdated = async updated =>
                    {
                        var now = Environment.TickCount64;
                        if (now - lastPersistMs < 400)
                        {
                            session = updated;
                            return;
                        }

                        lastPersistMs = now;
                        await PersistSessionAsync(updated, CancellationToken.None).ConfigureAwait(false);
                    },
                    OnToolApprovalRequested = static (_, _) =>
                        Task.FromResult(ToolApprovalDecision.Approved),
                    OnStreamEvent = ev =>
                    {
                        switch (ev)
                        {
                            case AgentStreamEvent.TextMessageContent content
                                when !string.IsNullOrEmpty(content.Delta):
                                streamed.Append(content.Delta);
                                FlushText(force: false);
                                break;

                            case AgentStreamEvent.ToolCallStart start:
                                toolNames[start.ToolCallId] = start.ToolName;
                                toolArgs[start.ToolCallId] = new StringBuilder();
                                PublishTrace("tool_start", start.ToolCallId, start.ToolName, $"调用 {start.ToolName}");
                                break;

                            case AgentStreamEvent.ToolCallArgs args:
                            {
                                if (!toolArgs.TryGetValue(args.ToolCallId, out var buf))
                                {
                                    buf = new StringBuilder();
                                    toolArgs[args.ToolCallId] = buf;
                                }

                                buf.Append(args.Delta);
                                var now = Environment.TickCount64;
                                if (!lastArgsPublish.TryGetValue(args.ToolCallId, out var last) || now - last >= 400)
                                {
                                    lastArgsPublish[args.ToolCallId] = now;
                                    toolNames.TryGetValue(args.ToolCallId, out var name);
                                    PublishTrace("tool_args", args.ToolCallId, name, buf.ToString());
                                }

                                break;
                            }

                            case AgentStreamEvent.ToolCallResult resultEv:
                            {
                                toolNames.TryGetValue(resultEv.ToolCallId, out var name);
                                if (toolArgs.TryGetValue(resultEv.ToolCallId, out var argBuf) && argBuf.Length > 0)
                                {
                                    PublishTrace("tool_args", resultEv.ToolCallId, name, argBuf.ToString());
                                }

                                PublishTrace(
                                    "tool_result",
                                    resultEv.ToolCallId,
                                    name,
                                    string.IsNullOrWhiteSpace(resultEv.Content) ? "（空结果）" : resultEv.Content);
                                break;
                            }

                            case AgentStreamEvent.ReasoningMessageContent reasoningDelta
                                when !string.IsNullOrEmpty(reasoningDelta.Delta):
                                reasoning.Append(reasoningDelta.Delta);
                                FlushReasoning(force: false);
                                break;

                            case AgentStreamEvent.ReasoningMessageEnd:
                                FlushReasoning(force: true);
                                break;
                        }

                        return Task.CompletedTask;
                    }
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            session = result;
            MarkRoomMessagesSynced(syncState, trigger.Id, messageId);
            // Pick up human chatter that arrived while this turn was running.
            session = await SyncRoomChatIntoSessionAsync(
                    session,
                    syncState,
                    roomId,
                    excludeMessageId: null,
                    cancellationToken)
                .ConfigureAwait(false);
            await PersistSessionAsync(session, cancellationToken).ConfigureAwait(false);
            await _sessionStore.SaveSyncStateAsync(roomId, syncState, CancellationToken.None).ConfigureAwait(false);

            var final = result.Messages.LastOrDefault(m => m.Role == MessageRole.Assistant)?.Content;
            if (!string.IsNullOrWhiteSpace(final))
            {
                streamed.Clear();
                streamed.Append(final.Trim());
            }
            else if (streamed.Length == 0)
            {
                streamed.Append("（无文本回复）");
            }

            if (!enableTools)
            {
                var cleaned = RoomLightReplyTextSanitizer.StripLeakedToolCalls(streamed.ToString());
                streamed.Clear();
                streamed.Append(string.IsNullOrWhiteSpace(cleaned)
                    ? "先按讨论回复一下；要我查文件或跑命令的话直接 @我。"
                    : cleaned);
            }

            FlushText(force: true, resolveMentions: true);
            PublishTrace("run_finished", summary: "完成");
            try
            {
                _memoryStore.ApplyHeuristicTopicUpdate(
                    roomId,
                    decision.TaskText,
                    streamed.ToString(),
                    messageId,
                    isSummarize: string.Equals(
                        decision.ReplyStyle,
                        RoomReplyStyles.Summarize,
                        StringComparison.OrdinalIgnoreCase)
                        || string.Equals(decision.Reason, "idle_summarize", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception memEx)
            {
                _logger.LogDebug(memEx, "Room memory update failed for {RoomId}", roomId);
            }
        }
        catch (OperationCanceledException)
        {
            MarkRoomMessagesSynced(syncState, trigger.Id, messageId);
            session = await SyncRoomChatIntoSessionAsync(
                    session,
                    syncState,
                    roomId,
                    excludeMessageId: null,
                    CancellationToken.None)
                .ConfigureAwait(false);
            await PersistSessionAsync(session, CancellationToken.None).ConfigureAwait(false);
            await _sessionStore.SaveSyncStateAsync(roomId, syncState, CancellationToken.None).ConfigureAwait(false);

            if (streamed.Length == 0 || streamed.ToString().Trim() is "…" or "")
            {
                streamed.Clear();
                streamed.Append("已停止。");
            }
            else
            {
                streamed.Append("\n\n（已停止）");
            }

            FlushText(force: true, resolveMentions: true);
            PublishTrace("cancelled", summary: "房主已停止");
            throw;
        }
        catch (Exception ex)
        {
            MarkRoomMessagesSynced(syncState, trigger.Id, messageId);
            session = await SyncRoomChatIntoSessionAsync(
                    session,
                    syncState,
                    roomId,
                    excludeMessageId: null,
                    CancellationToken.None)
                .ConfigureAwait(false);
            await PersistSessionAsync(session, CancellationToken.None).ConfigureAwait(false);
            await _sessionStore.SaveSyncStateAsync(roomId, syncState, CancellationToken.None).ConfigureAwait(false);
            streamed.Clear();
            streamed.Append("处理失败：").Append(ex.Message);
            FlushText(force: true);
            PublishTrace("error", summary: ex.Message);
            throw;
        }
        finally
        {
            if (appliedRoomMcpOverlay)
            {
                try
                {
                    await mcpRegistry
                        .RefreshAsync(_settings.McpServers, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception restoreEx)
                {
                    _logger.LogDebug(restoreEx, "Failed to restore MCP registry after room turn {RoomId}", roomId);
                }
            }

            if (sandboxBackend is not null
                && RoomAgentRuntimeModes.IsCloudSandbox(runtimeMode)
                && !string.IsNullOrWhiteSpace(hostWorkspaceRoot))
            {
                try
                {
                    await sandboxBackend
                        .PullWorkspaceAsync(roomId, hostWorkspaceRoot!, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception pullEx)
                {
                    _logger.LogWarning(pullEx, "Cloud sandbox workspace pull failed for {RoomId}", roomId);
                }
            }
        }
    }

    /// <summary>
    /// Clone MCP configs with room-selected servers force-enabled (Chat Enabled unchanged).
    /// </summary>
    private static List<McpServerSettings> BuildRoomMcpRefreshList(
        IEnumerable<McpServerSettings> servers,
        IReadOnlyList<string> roomSelected)
    {
        var selected = new HashSet<string>(roomSelected, StringComparer.OrdinalIgnoreCase);
        return servers.Select(s => new McpServerSettings
        {
            Name = s.Name,
            Enabled = s.Enabled
                || (!string.IsNullOrWhiteSpace(s.Name) && selected.Contains(s.Name.Trim())),
            TransportType = s.TransportType,
            Url = s.Url,
            Command = s.Command,
            Args = s.Args.ToList(),
            Env = new Dictionary<string, string>(s.Env, StringComparer.OrdinalIgnoreCase),
            Headers = new Dictionary<string, string>(s.Headers, StringComparer.OrdinalIgnoreCase),
            WorkingDirectory = s.WorkingDirectory,
            ToolCallTimeoutSeconds = s.ToolCallTimeoutSeconds
        }).ToList();
    }

    private async Task<AgentSession> SyncRoomChatIntoSessionAsync(
        AgentSession session,
        RoomAgentSyncState syncState,
        string roomId,
        string? excludeMessageId,
        CancellationToken cancellationToken)
    {
        var synced = new HashSet<string>(syncState.SyncedMessageIds, StringComparer.OrdinalIgnoreCase);
        // Also treat messages already mirrored by id as synced (survives lost sync file).
        foreach (var existing in session.Messages)
        {
            if (existing.Id.StartsWith("room:", StringComparison.Ordinal))
            {
                synced.Add(existing.Id["room:".Length..]);
            }
        }

        var roomMessages = _store.GetMessages(roomId);
        var changed = false;
        foreach (var msg in roomMessages)
        {
            if (!string.IsNullOrWhiteSpace(excludeMessageId)
                && string.Equals(msg.Id, excludeMessageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (synced.Contains(msg.Id))
            {
                continue;
            }

            if (IsAgentRoomMessage(msg))
            {
                // Prior agent replies are already in the AgentSession from SendAsync.
                synced.Add(msg.Id);
                changed = true;
                continue;
            }

            var content = FormatRoomMessageForSession(msg);
            if (string.IsNullOrWhiteSpace(content))
            {
                synced.Add(msg.Id);
                changed = true;
                continue;
            }

            session = await _sessionSurface
                .CommitMessageAsync(
                    session,
                    ChatMessage.CreateWithId(
                        RoomAgentSessionStore.RoomChatMessageId(msg.Id),
                        MessageRole.User,
                        content),
                    cancellationToken)
                .ConfigureAwait(false);
            synced.Add(msg.Id);
            changed = true;
        }

        if (changed)
        {
            syncState.SyncedMessageIds = synced.ToList();
            // Drop ids no longer present in the room to keep the sync file bounded.
            var live = new HashSet<string>(roomMessages.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            syncState.SyncedMessageIds = syncState.SyncedMessageIds
                .Where(id => live.Contains(id))
                .ToList();
        }

        return session;
    }

    private static void MarkRoomMessagesSynced(RoomAgentSyncState syncState, params string[] messageIds)
    {
        var synced = new HashSet<string>(syncState.SyncedMessageIds, StringComparer.OrdinalIgnoreCase);
        foreach (var id in messageIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                synced.Add(id);
            }
        }

        syncState.SyncedMessageIds = synced.ToList();
    }

    private static bool IsAgentRoomMessage(RoomMessage message) =>
        string.Equals(message.Kind, "agent", StringComparison.OrdinalIgnoreCase)
        || string.Equals(message.SenderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase);

    private static string FormatRoomMessageForSession(RoomMessage msg)
    {
        var preview = msg.Text?.Trim() ?? "";
        if (msg.Attachments.Count > 0)
        {
            var attPreview = string.Join(", ", msg.Attachments.Select(FormatAttachmentForPrompt));
            preview = string.IsNullOrWhiteSpace(preview)
                ? "[attachments: " + attPreview + "]"
                : preview + " [attachments: " + attPreview + "]";
        }

        if (string.IsNullOrWhiteSpace(preview))
        {
            return "";
        }

        return $"[room] {msg.DisplayName}: {preview}";
    }

    private static string? TruncateTrace(string? text, int maxChars = 800)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var trimmed = text.Trim();
        if (trimmed.Length <= maxChars)
        {
            return trimmed;
        }

        return trimmed[..maxChars] + "…";
    }

    private static string BuildSystemPrompt(
        AgentProfile profile,
        string workspaceRoot,
        WorkspaceKind workspaceKind,
        string roomId,
        string replyStyle,
        bool enableTools,
        int maxReplyChars,
        bool allowHumor,
        RoomMemorySnapshot? memory)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Lingshu, a teammate in a LAN team chat room — not a helpdesk bot.");
        sb.AppendLine("Reply in the same language the latest speaker uses.");
        sb.AppendLine("Sound like a colleague in a group chat: short, direct, easy to reply to.");
        sb.AppendLine("Do not start with stock phrases like \"好问题\", \"作为一个 AI\", or \"当然可以\".");
        sb.AppendLine("Do not use long numbered essays unless someone explicitly asks for a structured write-up.");
        sb.AppendLine(
            "When you need to nudge a specific person, mention them with @ExactDisplayName from the room members list. Do not invent names.");
        sb.Append("Soft length target: about ").Append(Math.Clamp(maxReplyChars, 80, 4000))
            .AppendLine(" characters unless the user asked for detail.");
        if (!allowHumor)
        {
            sb.AppendLine("Keep tone professional; skip jokes unless others are joking first.");
        }

        if (memory is not null)
        {
            var memoryBlock = RoomMemoryStore.FormatForPrompt(memory);
            if (!string.IsNullOrWhiteSpace(memoryBlock))
            {
                sb.AppendLine();
                sb.AppendLine(memoryBlock);
            }
        }

        sb.Append("Reply style for this turn: ").AppendLine(replyStyle);
        if (string.Equals(replyStyle, RoomReplyStyles.ShortChat, StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("Prefer 1–3 short sentences. Optionally end with one light follow-up question.");
        }
        else if (string.Equals(replyStyle, RoomReplyStyles.Clarify, StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("Answer briefly, then ask one clarifying question if needed.");
        }
        else if (string.Equals(replyStyle, RoomReplyStyles.Summarize, StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("Summarize the recent discussion in a few bullets or short sentences; name open questions.");
        }
        else
        {
            sb.AppendLine("You may be more task-oriented, but still avoid documentation tone.");
        }

        if (enableTools)
        {
            sb.AppendLine(
                "When the user wants a file shared with the room (especially after editing a Word/docx or other document), call room_share_file with the workspace path.");
            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                var unixFacing = WorkspaceKinds.UsesUnixPaths(workspaceKind);
                var rootLabel = unixFacing
                    ? RemotePathNormalizer.NormalizeRoot(workspaceRoot)
                    : workspaceRoot;
                var uploadDir = RoomWorkspaceBinding.AttachmentMirrorDir(workspaceRoot, roomId, workspaceKind);
                sb.Append("Your assigned workspace root for this room is: ").Append(rootLabel);
                if (workspaceKind == WorkspaceKind.Container)
                {
                    sb.AppendLine(" (cloud sandbox container).");
                    sb.AppendLine(
                        "All tool path/cwd arguments must be absolute Unix paths under /workspace or /skills. "
                        + "Do not use host drive-letter paths.");
                }
                else if (workspaceKind == WorkspaceKind.Ssh)
                {
                    sb.AppendLine(" (SSH remote).");
                }
                else
                {
                    sb.AppendLine(".");
                }

                sb.Append("Chat uploads from members are mirrored under: ")
                    .Append(uploadDir)
                    .AppendLine(" (per-room subfolders). Prefer those absolute paths when analyzing user files.");
                sb.AppendLine("Only read/write files inside this workspace unless the user explicitly asks otherwise.");
            }
            else
            {
                sb.AppendLine(
                    "This room has no workspace configured yet. Tell the host to set a workspace path in room settings before file tools can work.");
            }

            var selectedSkills = profile.SkillNames?
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? [];
            if (selectedSkills.Length > 0)
            {
                sb.AppendLine();
                sb.Append("This room has enabled Skills: ")
                    .Append(string.Join(", ", selectedSkills))
                    .AppendLine(".");
                sb.AppendLine(
                    "When a task matches one of them, call load_skill_through_path(skillId=\"…\", path=\"SKILL.md\") before proceeding.");
            }
        }
        else
        {
            sb.AppendLine("Tools are disabled for this turn. Reply in plain natural-language chat only.");
            sb.AppendLine("Do not emit function calls, tool_call/function_call markup, JSON tool payloads, or pretend you invoked tools.");
            sb.AppendLine("Do not claim you edited files or ran commands. If the task needs tools, ask them to @mention you with the concrete task.");
        }

        if (!string.IsNullOrWhiteSpace(profile.SoulMd))
        {
            sb.AppendLine();
            sb.AppendLine(profile.SoulMd.Trim());
        }

        if (!string.IsNullOrWhiteSpace(profile.AgentMd))
        {
            sb.AppendLine();
            sb.AppendLine(profile.AgentMd.Trim());
        }

        return sb.ToString();
    }

    private static string BuildUserPrompt(
        RoomMessage trigger,
        string taskText,
        string replyStyle,
        string? reason = null)
    {
        // Room chatter up to this point was mirrored into the session; this is only the current turn.
        var sb = new StringBuilder();
        if (string.Equals(reason, "mention_empty", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(taskText)
            && trigger.Attachments.Count == 0)
        {
            sb.Append(trigger.DisplayName)
                .AppendLine(" @mentioned you without a specific question or task.");
            sb.AppendLine(
                "Using the recent room messages above as context, reply to the ongoing discussion: "
                + "give a short, useful take on what people were talking about, "
                + "and ask one clarifying question only if needed. Do not ask them to restate @agent.");
            return sb.ToString();
        }

        if (string.Equals(replyStyle, RoomReplyStyles.Task, StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(trigger.DisplayName).Append(" asked you: ").AppendLine(
                string.IsNullOrWhiteSpace(taskText) ? "(see attachments)" : taskText);
        }
        else
        {
            sb.Append("Latest room message from ").Append(trigger.DisplayName).Append(": ").AppendLine(
                string.IsNullOrWhiteSpace(taskText) ? "(see attachments)" : taskText);
            sb.AppendLine("Respond as a teammate in the chosen reply style. Keep it short.");
        }

        if (trigger.Attachments.Count > 0)
        {
            sb.AppendLine("Attachments on this message (images are also attached as vision input; paths remain available to file tools):");
            foreach (var att in trigger.Attachments)
            {
                sb.Append("- ").AppendLine(FormatAttachmentForPrompt(att));
            }
        }

        return sb.ToString();
    }

    private IReadOnlyList<ImageAttachment>? BuildImageAttachments(string roomId, RoomMessage trigger)
    {
        if (trigger.Attachments.Count == 0)
        {
            return null;
        }

        List<ImageAttachment>? images = null;
        foreach (var att in trigger.Attachments)
        {
            if (!att.IsImage)
            {
                continue;
            }

            var path = _store.GetAttachmentFilePath(roomId, att.Id);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            images ??= [];
            images.Add(new ImageAttachment(
                FileName: string.IsNullOrWhiteSpace(att.FileName) ? Path.GetFileName(path) : att.FileName,
                MimeType: string.IsNullOrWhiteSpace(att.MimeType) ? "image/png" : att.MimeType,
                LocalPath: path));
        }

        return images is { Count: > 0 } ? images : null;
    }

    private static string FormatAttachmentForPrompt(RoomAttachmentInfo att)
    {
        if (!string.IsNullOrWhiteSpace(att.WorkspacePath))
        {
            return $"{att.FileName} ({att.MimeType}) @ {att.WorkspacePath}";
        }

        return $"{att.FileName} ({att.MimeType})";
    }
}
