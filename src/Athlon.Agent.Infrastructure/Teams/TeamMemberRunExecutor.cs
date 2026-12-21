using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Core.Debug;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Plan;
using Athlon.Agent.Core.RuntimeDiagnostics;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.Terminal;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Infrastructure.Knowledge;
using Athlon.Agent.Infrastructure.SubAgents;
using Microsoft.Extensions.DependencyInjection;

namespace Athlon.Agent.Infrastructure.Teams;

public sealed class TeamMemberRunExecutor(
    AppSettings settings,
    IServiceProvider serviceProvider,
    IFileStorageService storage,
    ITeamTaskStore taskStore,
    ITeamTraceStore traceStore,
    ISessionKnowledgeState sessionKnowledgeState,
    IJsonFileStore jsonFileStore,
    TeamMemberSystemPromptOrchestrator promptOrchestrator,
    IActiveAgentSessionContext activeSessionContext,
    IAgentRunContextAccessor runContextAccessor,
    ISessionHarnessState sessionHarnessState,
    IDebugPhaseAccessor debugPhaseAccessor,
    IPlanPhaseAccessor planPhaseAccessor,
    WorkspaceGuard workspaceGuard,
    IBrowserWorkspaceState browserWorkspaceState,
    ITerminalWorkspaceState terminalWorkspaceState,
    IMcpRegistry mcpRegistry,
    IAppLogger logger) : ITeamMemberRunExecutor
{
    private readonly IAppLogger _logger = logger.ForContext("TeamMemberRunExecutor");

    public async Task<TeamMemberRunOutcome> ExecuteAsync(
        TeamTask task,
        AgentProfile profile,
        string memberSessionId,
        string message,
        bool isLeader,
        CancellationToken cancellationToken = default)
    {
        var usage = serviceProvider.GetService<ISessionUsageAccumulator>();
        var before = usage?.Get(memberSessionId);
        try
        {
            var outcome = await ExecuteCoreAsync(task, profile, memberSessionId, message, isLeader, cancellationToken)
                .ConfigureAwait(false);
            if (usage is not null && before is not null)
            {
                var after = usage.Get(memberSessionId);
                outcome.PromptTokens = Math.Max(0, after.PromptTokens - before.PromptTokens);
                outcome.CompletionTokens = Math.Max(0, after.CompletionTokens - before.CompletionTokens);
            }

            return outcome;
        }
        finally
        {
            if (!isLeader)
            {
                var subTaskId = task.SubTasks.FirstOrDefault(s =>
                        string.Equals(s.MemberSessionId, memberSessionId, StringComparison.OrdinalIgnoreCase))
                    ?.Id;
                if (subTaskId is not null)
                {
                    TeamFileLeaseRegistry.ReleaseAll(task.RootSessionId, task.TaskId, subTaskId);
                }
            }
        }
    }

    private async Task<TeamMemberRunOutcome> ExecuteCoreAsync(
        TeamTask task,
        AgentProfile profile,
        string memberSessionId,
        string message,
        bool isLeader,
        CancellationToken cancellationToken)
    {
        if (!settings.Teams.Enabled)
        {
            return TeamMemberRunOutcome.Fail("Teams feature is disabled.");
        }

        // Leaders always use fixed orchestration tools — ignore any stale profile allow-list
        // from older configs that may have included file/MCP/skills.
        var allowList = isLeader
            ? TeamToolDefaults.DefaultLeaderAllowList
            : TeamToolDefaults.ResolveAllowList(profile, isLeader: false);
        var localTools = serviceProvider.GetServices<IAgentTool>();
        var router = new ProfileToolRouter(
            allowList,
            isLeader,
            localTools,
            mcpRegistry,
            settings,
            activeSessionContext,
            sessionKnowledgeState,
            sessionHarnessState,
            runContextAccessor,
            debugPhaseAccessor,
            planPhaseAccessor,
            workspaceGuard,
            browserWorkspaceState,
            terminalWorkspaceState,
            runtimeDiagnosticEventSink: serviceProvider.GetService<IRuntimeDiagnosticEventSink>(),
            logger: logger);

        var rootSession = await storage.LoadSessionAsync(task.RootSessionId, cancellationToken)
            .ConfigureAwait(false);

        var memberDir = ResolveMemberWorkingDirectory(task, memberSessionId, isLeader);
        Directory.CreateDirectory(memberDir);
        if (isLeader)
        {
            await TrySeedLeaderSessionFromLegacyAsync(task, memberDir, cancellationToken).ConfigureAwait(false);
        }

        var sessionPath = Path.Combine(memberDir, "session.json");
        AgentSession session;
        if (File.Exists(sessionPath))
        {
            session = await jsonFileStore.LoadAsync<AgentSession>(sessionPath, cancellationToken).ConfigureAwait(false)
                ?? CreateMemberSession(task, memberSessionId, profile, rootSession);
            // Keep session id stable when continuing a shared Leader transcript.
            if (!string.Equals(session.Id, memberSessionId, StringComparison.Ordinal))
            {
                session = session with { Id = memberSessionId };
            }
        }
        else
        {
            session = CreateMemberSession(task, memberSessionId, profile, rootSession);
        }

        session = InheritWorkspaceFromRoot(session, rootSession);
        var sessionSurface = serviceProvider.GetService<Athlon.Agent.Core.SessionEvents.SessionSurfaceAccess>()
            ?? new Athlon.Agent.Core.SessionEvents.SessionSurfaceAccess();
        session = await sessionSurface.SyncModelCacheAsync(session, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(profile.ModelNameOverride))
        {
            session = session with { ModelName = profile.ModelNameOverride };
        }

        var ignorePatterns = WorkspaceSessionResolver.ResolveIgnorePatterns(session, settings);
        var workspaceKind = runContextAccessor.Current?.WorkspaceKind
            ?? WorkspaceSessionResolver.ResolveKind(session, settings);
        var workspaceRoot = WorkspaceSessionResolver.NormalizeRoot(session, settings)
            ?? runContextAccessor.Current?.WorkspaceRoot;

        var parentSeed = rootSession?.WithWorkspace(session.ActiveWorkspace, session.ActiveWorkspaceId)
            ?? new AgentSession(
                task.RootSessionId,
                string.Empty,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                session.ActiveWorkspace,
                null,
                settings.Model.ModelName,
                [])
            {
                ActiveWorkspaceId = session.ActiveWorkspaceId
            };

        var parentContext = runContextAccessor.Current
            ?? AgentRunContext.CreateRoot(
                parentSeed,
                IdGen.NewId(),
                router,
                promptOrchestrator,
                ignorePatterns,
                workspaceKind);

        var completePrompt = BuildCompletePrompt(profile, isLeader, task);
        // Leaders: MaxModelToolRounds. Workers: MaxWorkerModelToolRounds (0 = unlimited).
        int? maxRounds = isLeader
            ? profile.MaxModelToolRounds ?? settings.Teams.MaxModelToolRounds
            : settings.Teams.MaxWorkerModelToolRounds > 0
                ? settings.Teams.MaxWorkerModelToolRounds
                : null;
        var childContext = parentContext.CreateTeamMember(
            memberSessionId,
            task.TaskId,
            profile.Id,
            router,
            promptOrchestrator,
            role: profile.Name,
            loopOptions: new AgentLoopOptions { MaxModelToolRounds = maxRounds },
            workspaceRoot,
            ignorePatterns,
            completeSystemPrompt: completePrompt,
            teamId: task.TeamId,
            isLeader: isLeader);

        var subTaskId = task.SubTasks.FirstOrDefault(s =>
                string.Equals(s.MemberSessionId, memberSessionId, StringComparison.OrdinalIgnoreCase))
            ?.Id;

        // Leaders orchestrate only — strip skills / MCP / knowledge so they cannot do Worker work.
        var profileOptions = new AgentProfileTurnOptions(
            ProfileId: profile.Id,
            ModelNameOverride: profile.ModelNameOverride,
            MaxModelToolRounds: maxRounds,
            SkillNames: isLeader ? Array.Empty<string>() : profile.SkillNames,
            McpServerNames: isLeader ? Array.Empty<string>() : profile.McpServerNames,
            ToolAllowList: allowList,
            KnowledgeModuleIds: isLeader ? Array.Empty<string>() : profile.KnowledgeModuleIds,
            IsLeader: isLeader,
            TeamTaskId: task.TaskId,
            RootSessionId: task.RootSessionId,
            SubTaskId: isLeader ? null : subTaskId);

        using var profileScope = AgentProfileTurnScope.Enter(profileOptions);
        using var reportBufferScope = TeamWorkerReportBuffer.Enter();
        using var runScope = runContextAccessor.Push(childContext);
        // Knowledge must be written after Push so ResolveSessionDirectory targets
        // teams/.../members/... rather than a top-level sessions/{memberId} folder.
        await EnsureKnowledgeAsync(memberSessionId, profile, task.RootSessionId, cancellationToken).ConfigureAwait(false);
        using var sessionScope = activeSessionContext.Enter(memberSessionId);
        using var workspaceScope = SessionWorkspaceScope.Enter(
            childContext.WorkspaceRoot,
            childContext.WorkspaceIgnorePatterns,
            childContext.WorkspaceKind);

        _logger.Information(
            "Starting team member run task={TaskId} profile={ProfileId} member={MemberId} leader={IsLeader}",
            task.TaskId,
            profile.Id,
            memberSessionId,
            isLeader);

        var lastPersistMs = 0L;
        var lastMessageCount = session.Messages.Count;
        var callbacks = new AgentTurnCallbacks
        {
            OnSessionUpdated = async updated =>
            {
                var countChanged = updated.Messages.Count != lastMessageCount;
                session = updated;
                lastMessageCount = updated.Messages.Count;
                var now = Environment.TickCount64;
                // Always flush when a new message/tool row appears; throttle pure content churn.
                if (!countChanged && now - lastPersistMs < 400)
                {
                    return;
                }

                lastPersistMs = now;
                try
                {
                    // Write directly under the member directory so Trace Tools can poll mid-turn
                    // without depending on SessionRuntimeStore path/hydration for nested sessions.
                    await PersistMemberTranscriptAsync(memberDir, sessionPath, session, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort checkpoint; final save still happens below.
                }
            }
        };

        try
        {
            var orchestrator = serviceProvider.GetRequiredService<IAgentOrchestrator>();
            session = await orchestrator.SendAsync(session, message.Trim(), null, callbacks, cancellationToken)
                .ConfigureAwait(false);
            await PersistMemberTranscriptAsync(memberDir, sessionPath, session, cancellationToken)
                .ConfigureAwait(false);

            var responseText = SubAgentResultFormatter.ExtractLastAssistantText(session) ?? "";
            var assistantToolRounds = session.Messages.Count(m =>
                m.Role == MessageRole.Assistant && !string.IsNullOrWhiteSpace(m.ToolCallsJson));
            var hitRoundCap = maxRounds is int cap && assistantToolRounds >= cap;

            // Prefer team_report_result when the Worker invoked it this turn.
            if (!isLeader && TeamWorkerReportBuffer.Current?.Report is { } reported)
            {
                var ok = reported.Status == TeamMemberResultStatus.Completed;
                await traceStore.AppendAsync(
                    task.RootSessionId,
                    task.TaskId,
                    new TeamTraceEvent
                    {
                        Type = "worker.reported",
                        NodeId = subTaskId ?? memberSessionId,
                        SubTaskId = subTaskId,
                        Message = $"accepted tool report status={reported.Status}"
                    },
                    cancellationToken).ConfigureAwait(false);

                if (ok)
                {
                    return new TeamMemberRunOutcome
                    {
                        Ok = true,
                        ResponseText = reported.ResponseText,
                        Session = session,
                        UsedReportTool = true,
                        HitToolRoundCap = hitRoundCap
                    };
                }

                return new TeamMemberRunOutcome
                {
                    Ok = false,
                    ResponseText = reported.ResponseText,
                    Error =
                        $"status={reported.Status}; verdict={reported.Verdict ?? "-"}; {TeamWorkerHelpers.Truncate(reported.ResponseText, 500)}",
                    Session = session,
                    UsedReportTool = true,
                    HitToolRoundCap = hitRoundCap
                };
            }

            var parsed = TeamMemberResultParser.Parse(responseText);

            // Leader handoff: success is decided by tool side effects in the orchestrator.
            // needs_leader / blocked / missing ## Result after dispatch must not fail the task.
            if (isLeader)
            {
                if (string.IsNullOrWhiteSpace(responseText))
                {
                    return TeamMemberRunOutcome.Fail("Team member finished without assistant text.");
                }

                if (parsed.Status is TeamMemberResultStatus.NeedsLeader
                    or TeamMemberResultStatus.Blocked
                    or TeamMemberResultStatus.Completed
                    or TeamMemberResultStatus.Invalid)
                {
                    return TeamMemberRunOutcome.Success(responseText, session);
                }

                // status=failed from Leader text — still return response; orchestrator keeps
                // Queued / AwaitingHuman / FinalResult when present.
                return new TeamMemberRunOutcome
                {
                    Ok = false,
                    ResponseText = responseText,
                    Error = $"status={parsed.Status}; {TeamWorkerHelpers.Truncate(parsed.FindingsSummary ?? responseText, 500)}"
                };
            }

            // Workers often end on a mid-turn progress note after tools succeed. Nudge (default ×2)
            // for a structured ## Result before synthesizing needs_leader.
            var maxNudges = Math.Max(0, settings.Teams.MaxWorkerResultNudges);
            var nudgeCount = 0;
            while (parsed.Status == TeamMemberResultStatus.Invalid
                   && nudgeCount < maxNudges
                   && !cancellationToken.IsCancellationRequested)
            {
                nudgeCount++;
                _logger.Warning(
                    "Worker result format invalid; nudge {Nudge}/{Max} for ## Result task={TaskId} member={MemberId} preview={Preview}",
                    nudgeCount,
                    maxNudges,
                    task.TaskId,
                    memberSessionId,
                    TeamWorkerHelpers.Truncate(responseText, 160));

                await traceStore.AppendAsync(
                    task.RootSessionId,
                    task.TaskId,
                    new TeamTraceEvent
                    {
                        Type = "worker.result_nudge",
                        NodeId = memberSessionId,
                        Message = $"nudge={nudgeCount}/{maxNudges}; preview={TeamWorkerHelpers.Truncate(responseText, 160)}"
                    },
                    cancellationToken).ConfigureAwait(false);

                session = await orchestrator
                    .SendAsync(session, BuildResultFormatNudge(), null, callbacks, cancellationToken)
                    .ConfigureAwait(false);
                await PersistMemberTranscriptAsync(memberDir, sessionPath, session, cancellationToken)
                    .ConfigureAwait(false);

                responseText = SubAgentResultFormatter.ExtractLastAssistantText(session) ?? responseText;
                parsed = TeamMemberResultParser.Parse(responseText);
            }

            if (parsed.Status == TeamMemberResultStatus.Invalid)
            {
                var synthesized = BuildSynthesizedNeedsLeaderResult(responseText);
                await traceStore.AppendAsync(
                    task.RootSessionId,
                    task.TaskId,
                    new TeamTraceEvent
                    {
                        Type = "worker.result_invalid",
                        NodeId = memberSessionId,
                        Message =
                            $"nudges={nudgeCount}; synthesized=needs_leader; preview={TeamWorkerHelpers.Truncate(responseText, 200)}"
                    },
                    cancellationToken).ConfigureAwait(false);

                return new TeamMemberRunOutcome
                {
                    Ok = false,
                    ResponseText = synthesized,
                    Error =
                        $"status={TeamMemberResultStatus.NeedsLeader}; Worker did not emit a valid ## Result after {nudgeCount} nudge(s).",
                    Session = session,
                    ResultNudgeCount = nudgeCount,
                    SynthesizedNeedsLeader = true,
                    HitToolRoundCap = hitRoundCap
                };
            }

            if (!TeamMemberResultParser.IsSuccessful(parsed))
            {
                // Surface structured non-success so ApplyWorkerResultAsync can mark Failed
                // while preserving the full response for Leader collect / memory.
                return new TeamMemberRunOutcome
                {
                    Ok = false,
                    ResponseText = responseText,
                    Error =
                        $"status={parsed.Status}; verdict={parsed.Verdict ?? "-"}; {TeamWorkerHelpers.Truncate(parsed.FindingsSummary ?? responseText, 500)}",
                    Session = session,
                    ResultNudgeCount = nudgeCount,
                    HitToolRoundCap = hitRoundCap
                };
            }

            return new TeamMemberRunOutcome
            {
                Ok = true,
                ResponseText = responseText,
                Session = session,
                ResultNudgeCount = nudgeCount,
                HitToolRoundCap = hitRoundCap
            };
        }
        catch (OperationCanceledException)
        {
            await PersistMemberTranscriptAsync(memberDir, sessionPath, session, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Team member run failed task={TaskId} member={MemberId}", task.TaskId, memberSessionId);
            return TeamMemberRunOutcome.Fail(ex.Message);
        }
    }

    private async Task PersistMemberTranscriptAsync(
        string memberDir,
        string sessionPath,
        AgentSession session,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(memberDir);
        await jsonFileStore.SaveAsync(sessionPath, session, cancellationToken).ConfigureAwait(false);

        // Snapshot conversation.jsonl for Trace Tools polling. Prefer a full rewrite so mid-turn
        // Upserts from SessionRuntimeStore (possibly under a different path) cannot leave a stale log.
        var conversationPath = Path.Combine(memberDir, "conversation.jsonl");
        var builder = new StringBuilder(Math.Max(256, session.Messages.Count * 128));
        foreach (var message in session.Messages)
        {
            if (message.Role is MessageRole.System or MessageRole.Compaction)
            {
                continue;
            }

            builder.AppendLine(JsonSerializer.Serialize(message, JsonFileStore.JsonLineOptions));
        }

        await File.WriteAllTextAsync(conversationPath, builder.ToString(), Encoding.UTF8, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureKnowledgeAsync(
        string memberSessionId,
        AgentProfile profile,
        string rootSessionId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> moduleIds = profile.KnowledgeModuleIds;
        if (profile.InheritSessionKnowledge && moduleIds.Count == 0)
        {
            var rootSnapshot = sessionKnowledgeState.GetSnapshot(rootSessionId);
            if (rootSnapshot.ModuleIds.Count == 0)
            {
                await sessionKnowledgeState.LoadAsync(rootSessionId, cancellationToken).ConfigureAwait(false);
                rootSnapshot = sessionKnowledgeState.GetSnapshot(rootSessionId);
            }

            moduleIds = rootSnapshot.ModuleIds.ToArray();
        }

        if (moduleIds.Count == 0)
        {
            return;
        }

        await sessionKnowledgeState.SaveAsync(
            memberSessionId,
            new SessionKnowledgeSnapshot(
                Enabled: true,
                ModuleIds: new HashSet<string>(moduleIds, StringComparer.OrdinalIgnoreCase)),
            cancellationToken).ConfigureAwait(false);
    }

    private string ResolveMemberWorkingDirectory(TeamTask task, string memberSessionId, bool isLeader)
    {
        if (isLeader && !string.IsNullOrWhiteSpace(task.TeamId))
        {
            return taskStore.ResolveLeaderDirectory(task.RootSessionId, task.TeamId);
        }

        return taskStore.ResolveMemberDirectory(task.RootSessionId, task.TaskId, memberSessionId);
    }

    /// <summary>
    /// One-time migration: copy the newest per-task Leader transcript into the stable Leader dir
    /// so upgrading mid-Chat does not drop prior Teams turns.
    /// </summary>
    private async Task TrySeedLeaderSessionFromLegacyAsync(
        TeamTask task,
        string leaderDir,
        CancellationToken cancellationToken)
    {
        var sessionPath = Path.Combine(leaderDir, "session.json");
        if (File.Exists(sessionPath))
        {
            return;
        }

        try
        {
            var prior = await taskStore.ListForRootSessionAsync(task.RootSessionId, cancellationToken)
                .ConfigureAwait(false);
            foreach (var old in prior
                         .Where(t =>
                             string.Equals(t.TeamId, task.TeamId, StringComparison.OrdinalIgnoreCase)
                             && !string.IsNullOrWhiteSpace(t.LeaderSessionId)
                             && !string.Equals(t.TaskId, task.TaskId, StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(t => t.UpdatedAt))
            {
                var legacyDir = taskStore.ResolveMemberDirectory(
                    old.RootSessionId,
                    old.TaskId,
                    old.LeaderSessionId!);
                var legacySession = Path.Combine(legacyDir, "session.json");
                if (!File.Exists(legacySession))
                {
                    continue;
                }

                Directory.CreateDirectory(leaderDir);
                foreach (var name in new[] { "session.json", "conversation.jsonl" })
                {
                    var src = Path.Combine(legacyDir, name);
                    var dst = Path.Combine(leaderDir, name);
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        File.Copy(src, dst, overwrite: false);
                    }
                }

                return;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Failed seeding Leader session from legacy path: {Error}", ex.Message);
        }
    }

    private AgentSession CreateMemberSession(
        TeamTask task,
        string memberSessionId,
        AgentProfile profile,
        AgentSession? rootSession)
    {
        var workspace = rootSession?.ActiveWorkspace
            ?? runContextAccessor.Current?.WorkspaceRoot
            ?? SessionWorkspaceScope.CurrentState?.RootPath;
        return new AgentSession(
            memberSessionId,
            string.Empty,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            workspace,
            null,
            profile.ModelNameOverride ?? settings.Model.ModelName,
            [])
        {
            ActiveWorkspaceId = rootSession?.ActiveWorkspaceId
        };
    }

    /// <summary>
    /// Keep Team member sessions aligned with the Chat root session workspace (path + id),
    /// matching SubAgent inheritance. Falls back to ambient run/scope workspace when the root
    /// session has none.
    /// </summary>
    private AgentSession InheritWorkspaceFromRoot(AgentSession member, AgentSession? rootSession)
    {
        var workspace = rootSession?.ActiveWorkspace
            ?? runContextAccessor.Current?.WorkspaceRoot
            ?? SessionWorkspaceScope.CurrentState?.RootPath;
        var workspaceId = rootSession?.ActiveWorkspaceId;

        if (string.IsNullOrWhiteSpace(workspace) && string.IsNullOrWhiteSpace(workspaceId))
        {
            return member;
        }

        if (string.Equals(member.ActiveWorkspace, workspace, StringComparison.OrdinalIgnoreCase)
            && string.Equals(member.ActiveWorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase))
        {
            return member;
        }

        return member.WithWorkspace(workspace, workspaceId);
    }

    private static string BuildCompletePrompt(AgentProfile profile, bool isLeader, TeamTask task)
    {
        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(profile.SoulMd))
        {
            sb.AppendLine(profile.SoulMd.Trim());
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(profile.AgentMd))
        {
            sb.AppendLine(profile.AgentMd.Trim());
            sb.AppendLine();
        }

        if (sb.Length == 0)
        {
            sb.AppendLine($"You are team member '{profile.Name}'.");
            if (!string.IsNullOrWhiteSpace(profile.Description))
            {
                sb.AppendLine(profile.Description.Trim());
            }

            sb.AppendLine();
        }

        sb.AppendLine($"Team task goal: {task.Goal}");
        if (isLeader)
        {
            sb.AppendLine(
                "You are the Team Leader. Workers are a pool — do NOT dispatch every Worker up front. "
                + "Pick assignees from team_list_members based on the goal and prior results; often start with one Worker. "
                + "Use team_* to create/dispatch only what you need now, then STOP after team_dispatch "
                + "(outer loop re-invokes you when workers finish — do not poll with team_progress/team_await). "
                + "When the steps are known, plan them in one team_plan call: dependents start automatically when "
                + "their dependencies succeed. Give parallel Workers disjoint write_scope values (shared workspace). "
                + "After team_dispatch you may end without a ## Result, or write status: needs_leader. "
                + "On re-invoke: collect results, then schedule the next Worker, redispatch a failed one, ask_user, or submit. "
                + "When verification fails, redispatch the implementer (or a fix subtask) with findings, then re-verify. "
                + "No per-worker iteration cap; when global repair rounds are exhausted, ask_user or submit with disposition=partial|failed. "
                + "Use team_progress / team_memory for shared state.");
            sb.AppendLine();
            sb.AppendLine("Optional Leader ## Result (not required after dispatch):");
            sb.AppendLine("status: needs_leader | completed | failed | blocked");
            return sb.ToString();
        }

        sb.AppendLine(
            "You are a Worker with an independent context. Do not call team_dispatch, team_submit_result, team_create_subtask, or sessions_*. "
            + "You may call team_progress, team_memory, and team_report_result. "
            + "Prefer team_report_result when finished. Otherwise your FINAL assistant message must be a ## Result block "
            + "with a required status: line (not a progress note).");
        sb.AppendLine();
        sb.AppendLine("Preferred: call team_report_result(status, findings, …).");
        sb.AppendLine("Fallback ## Result:");
        sb.AppendLine("status: completed | failed | blocked | needs_leader");
        sb.AppendLine("verdict: pass | fail   # optional; for verification workers");
        sb.AppendLine("fix_target_subtask_id: sub_xxx   # optional when verdict=fail");
        sb.AppendLine("accomplished:");
        sb.AppendLine("- ...");
        sb.AppendLine("findings:");
        sb.AppendLine("- ...");
        return sb.ToString();
    }

    private static string BuildResultFormatNudge() =>
        """
        Your previous final message was rejected as empty / preamble-only / invalid.
        Prefer calling team_report_result(status, findings, …) now.
        Or reply with ONLY a structured ## Result block (no mid-task chatter):

        ## Result
        status: completed
        accomplished:
        - <what you finished>
        findings:
        - <risks or leftovers>

        Use status: failed | blocked | needs_leader when appropriate. Keep status on its own line.
        """;

    internal static string BuildSynthesizedNeedsLeaderResult(string originalText)
    {
        var preview = TeamWorkerHelpers.Truncate(
            string.IsNullOrWhiteSpace(originalText) ? "(empty assistant text)" : originalText,
            1200);
        var sb = new StringBuilder();
        sb.AppendLine("## Result");
        sb.AppendLine("status: needs_leader");
        sb.AppendLine("findings:");
        sb.AppendLine("- Worker did not emit a valid status line after format nudges. Raw output follows.");
        sb.AppendLine("- " + preview);
        return sb.ToString();
    }
}
