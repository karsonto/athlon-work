using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;

namespace Athlon.Agent.Infrastructure.Teams;

public sealed class TeamTaskOrchestrator(
    AppSettings settings,
    ITeamDefinitionStore teamStore,
    IAgentProfileStore profileStore,
    ITeamTaskStore taskStore,
    ITeamTraceStore traceStore,
    ITeamMemoryStore memoryStore,
    ITeamMemberRunExecutor memberExecutor,
    IFileStorageService storage,
    IJsonFileStore jsonFileStore,
    IAppLogger logger) : ITeamTaskOrchestrator
{
    private readonly IAppLogger _logger = logger.ForContext("TeamTaskOrchestrator");

    public async Task<TeamTaskStartResult> BeginAsync(
        TeamTaskStartRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!settings.Teams.Enabled)
        {
            return TeamTaskStartResult.Fail("Teams feature is disabled.");
        }

        var team = await teamStore.GetAsync(request.TeamId, cancellationToken).ConfigureAwait(false);
        if (team is null)
        {
            return TeamTaskStartResult.Fail($"Team '{request.TeamId}' not found.");
        }

        var leader = await profileStore.GetAsync(team.LeaderProfileId, cancellationToken).ConfigureAwait(false);
        if (leader is null)
        {
            return TeamTaskStartResult.Fail($"Leader profile '{team.LeaderProfileId}' not found.");
        }

        var task = new TeamTask
        {
            TaskId = "tm_" + IdGen.NewId()[..10],
            TeamId = team.Id,
            RootSessionId = request.RootSessionId,
            Goal = request.Goal.Trim(),
            Status = TeamTaskStatus.Running,
            LeaderProfileId = leader.Id,
            // Stable across Team Tasks in the same Chat session so multi-turn Teams keep one Leader thread.
            LeaderSessionId = taskStore.StableLeaderSessionId(team.Id),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        await SaveLockedAsync(task, cancellationToken).ConfigureAwait(false);
        await traceStore.AppendAsync(
            task.RootSessionId,
            task.TaskId,
            new TeamTraceEvent { Type = "task.started", NodeId = "leader", Message = task.Goal },
            cancellationToken).ConfigureAwait(false);

        _logger.Information("Team task started id={TaskId} team={TeamId}", task.TaskId, team.Id);
        return TeamTaskStartResult.Success(task, "started");
    }

    public async Task<TeamTaskStartResult> StartAsync(
        TeamTaskStartRequest request,
        CancellationToken cancellationToken = default)
    {
        var began = await BeginAsync(request, cancellationToken).ConfigureAwait(false);
        if (!began.Ok)
        {
            return began;
        }

        var completed = await RunToCompletionAsync(
                began.Task.RootSessionId,
                began.Task.TaskId,
                cancellationToken,
                humanAnswer: null,
                progress: null)
            .ConfigureAwait(false);
        return TeamTaskStartResult.Success(
            completed,
            completed.FinalResult ?? completed.Error ?? "Team task finished.");
    }

    public Task<TeamTask?> GetTaskAsync(string rootSessionId, string taskId, CancellationToken cancellationToken = default) =>
        taskStore.GetAsync(rootSessionId, taskId, cancellationToken);

    public async Task<TeamTask> RunToCompletionAsync(
        string rootSessionId,
        string taskId,
        CancellationToken cancellationToken = default,
        string? humanAnswer = null,
        IProgress<TeamRunProgress>? progress = null)
    {
        var team = await LoadTeamForTaskAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false);
        var maxParallel = ResolveMaxParallel(team);

        AgentProfile leader;
        string leaderSessionId;
        string leaderKickoff;
        // "subId#attempt" results already shown to the Leader, so follow-ups only inline new ones.
        var reportedToLeader = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Team task '{taskId}' not found.");

            leader = await profileStore.GetAsync(task.LeaderProfileId ?? "", cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Leader profile missing.");

            leaderSessionId = task.LeaderSessionId ?? ("ldr_" + IdGen.NewId()[..10]);
            task.LeaderSessionId = leaderSessionId;
            if (task.Status is TeamTaskStatus.AwaitingHuman && !string.IsNullOrWhiteSpace(humanAnswer))
            {
                task.Status = TeamTaskStatus.Running;
                task.PendingHumanQuestion = null;
            }
            else if (task.Status is not TeamTaskStatus.Succeeded and not TeamTaskStatus.Failed and not TeamTaskStatus.Cancelled)
            {
                task.Status = TeamTaskStatus.Running;
            }

            await taskStore.SaveAsync(task, cancellationToken).ConfigureAwait(false);
            leaderKickoff = string.IsNullOrWhiteSpace(humanAnswer)
                ? await BuildLeaderKickoffAsync(task, cancellationToken).ConfigureAwait(false)
                : await BuildLeaderResumeAsync(task, humanAnswer!, reportedToLeader, cancellationToken).ConfigureAwait(false);
        }

        var inFlight = new Dictionary<string, Task<WorkerRunResult>>(StringComparer.OrdinalIgnoreCase);
        var needsLeader = true;
        var useInitialKickoff = true;
        var emptyStopNudgesUsed = 0;
        var leaderTurns = 0;
        var maxLeaderTurns = Math.Max(1, settings.Teams.MaxLeaderTurnsPerTask);
        var maxEmptyNudges = Math.Max(1, settings.Teams.MaxEmptyStopNudges);
        var runStartedAt = DateTimeOffset.UtcNow;
        var metricsAcc = new RunMetricsAccumulator();
        var consecutiveSynthesizedNeedsLeader = 0;
        var pauseNewWorkersForLeader = false;
        var taskBudgetSeconds = ResolveTaskBudgetSeconds(team);
        var deferredForScope = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emptyStopNudgePending = false;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (taskBudgetSeconds > 0
                    && (DateTimeOffset.UtcNow - runStartedAt).TotalSeconds >= taskBudgetSeconds)
                {
                    var budgetEscalated = await TryEscalateBudgetExceededAsync(
                            rootSessionId,
                            taskId,
                            runStartedAt,
                            taskBudgetSeconds)
                        .ConfigureAwait(false);
                    if (budgetEscalated is not null)
                    {
                        metricsAcc.TimedOut = true;
                        return await FinishRunAsync(budgetEscalated, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }
                }

                // Phase 1: start queued workers up to parallel cap (skipped when a failure needs Leader now).
                using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false))
                {
                    var task = await taskStore.GetAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false)
                        ?? throw new InvalidOperationException($"Team task '{taskId}' not found.");

                    if (TeamWorkerHelpers.IsTerminal(task.Status) || task.Status == TeamTaskStatus.AwaitingHuman)
                    {
                        return await FinishRunAsync(task, runStartedAt, leaderTurns, metricsAcc).ConfigureAwait(false);
                    }

                    await TraceAutoQueuedAsync(task, TeamWorkerHelpers.RefreshReady(task)).ConfigureAwait(false);
                    // Prefer in-flight count over disk Running so orphaned Running rows
                    // (e.g. after process restart) cannot starve the queue forever.
                    foreach (var orphan in task.SubTasks.Where(s =>
                                 s.Status == TeamSubTaskStatus.Running && !inFlight.ContainsKey(s.Id)))
                    {
                        orphan.Status = TeamSubTaskStatus.Queued;
                    }

                    if (!pauseNewWorkersForLeader)
                    {
                        var runningCount = inFlight.Count;
                        foreach (var sub in task.SubTasks.Where(s => s.Status == TeamSubTaskStatus.Queued).ToList())
                        {
                            if (inFlight.ContainsKey(sub.Id) || runningCount >= maxParallel)
                            {
                                continue;
                            }

                            // Overlapping declared write scopes run one after another, never concurrently.
                            var running = task.SubTasks.Where(s => inFlight.ContainsKey(s.Id));
                            if (TeamWorkerHelpers.FindWriteScopeConflict(sub, running) is { } blocker)
                            {
                                if (deferredForScope.Add(sub.Id))
                                {
                                    await traceStore.AppendAsync(
                                        task.RootSessionId,
                                        task.TaskId,
                                        new TeamTraceEvent
                                        {
                                            Type = "worker.deferred",
                                            NodeId = sub.Id,
                                            SubTaskId = sub.Id,
                                            Message = $"write_scope overlaps running {blocker.Id}; waiting"
                                        },
                                        cancellationToken).ConfigureAwait(false);
                                }

                                continue;
                            }

                            var started = await TryStartWorkerAsync(task, sub, cancellationToken).ConfigureAwait(false);
                            if (started is not null)
                            {
                                inFlight[sub.Id] = started;
                                runningCount++;
                            }
                        }
                    }

                    metricsAcc.MaxParallelObserved = Math.Max(metricsAcc.MaxParallelObserved, inFlight.Count);
                    await taskStore.SaveAsync(task, cancellationToken).ConfigureAwait(false);
                }

                // Phase 2: wait for any in-flight worker (no lock held), unless failure already needs Leader.
                if (inFlight.Count > 0 && !(pauseNewWorkersForLeader && needsLeader))
                {
                    var finished = await WaitForAnyWorkerAsync(inFlight.Values, cancellationToken).ConfigureAwait(false);
                    inFlight.Remove(finished.SubTaskId);
                    TeamWorkerCancellation.Unregister(rootSessionId, taskId, finished.SubTaskId);
                    await ApplyWorkerResultAsync(rootSessionId, taskId, finished, progress, metricsAcc)
                        .ConfigureAwait(false);

                    if (finished.Outcome.SynthesizedNeedsLeader)
                    {
                        consecutiveSynthesizedNeedsLeader++;
                    }
                    else if (!finished.Cancelled)
                    {
                        consecutiveSynthesizedNeedsLeader = 0;
                    }

                    if (consecutiveSynthesizedNeedsLeader >= 2
                        || await ShouldAutoEscalateRepairExhaustedAsync(rootSessionId, taskId).ConfigureAwait(false))
                    {
                        var escalated = await TryAutoEscalateToHumanAsync(
                                rootSessionId,
                                taskId,
                                consecutiveSynthesizedNeedsLeader >= 2
                                    ? BuildConsecutiveNeedsLeaderQuestion()
                                    : null)
                            .ConfigureAwait(false);
                        if (escalated is not null)
                        {
                            return await FinishRunAsync(escalated, runStartedAt, leaderTurns, metricsAcc)
                                .ConfigureAwait(false);
                        }
                    }

                    needsLeader = true;
                    if (RequiresImmediateLeader(finished) && inFlight.Count > 0)
                    {
                        pauseNewWorkersForLeader = true;
                    }

                    continue;
                }

                // Phase 3: decide Leader turn vs finalize.
                TeamTask snapshot;
                using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false))
                {
                    snapshot = await taskStore.GetAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false)
                        ?? throw new InvalidOperationException($"Team task '{taskId}' not found.");

                    if (TeamWorkerHelpers.IsTerminal(snapshot.Status) || snapshot.Status == TeamTaskStatus.AwaitingHuman)
                    {
                        return await FinishRunAsync(snapshot, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }

                    if (snapshot.SubTasks.Any(s => s.Status == TeamSubTaskStatus.Queued)
                        && inFlight.Count > 0
                        && !pauseNewWorkersForLeader)
                    {
                        // Slot was full earlier; wait for capacity then start more.
                        continue;
                    }

                    if (snapshot.SubTasks.Any(s => s.Status == TeamSubTaskStatus.Queued)
                        && inFlight.Count == 0
                        && !pauseNewWorkersForLeader)
                    {
                        // Orphaned Running on disk blocked starts; reclaim then retry.
                        foreach (var orphan in snapshot.SubTasks.Where(s =>
                                     s.Status == TeamSubTaskStatus.Running && !inFlight.ContainsKey(s.Id)))
                        {
                            orphan.Status = TeamSubTaskStatus.Queued;
                        }

                        await taskStore.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                        continue;
                    }

                    if (!needsLeader)
                    {
                        if (TryApplyRepairExhaustedEscalation(snapshot))
                        {
                            await taskStore.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                            await AppendAwaitingHumanTraceAsync(snapshot).ConfigureAwait(false);
                            return await FinishRunAsync(snapshot, runStartedAt, leaderTurns, metricsAcc)
                                .ConfigureAwait(false);
                        }

                        // Finalize while still holding the lock (SaveLocked would deadlock).
                        var finalized = await FinalizeIfIncompleteCoreAsync(snapshot).ConfigureAwait(false);
                        return await FinishRunAsync(finalized, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }

                    if (leaderTurns >= maxLeaderTurns)
                    {
                        snapshot.Status = TeamTaskStatus.Failed;
                        snapshot.Error =
                            $"MaxLeaderTurnsPerTask={maxLeaderTurns} reached. Ask the user or submit a partial/failed result next time.";
                        snapshot.CompletedAt = DateTimeOffset.UtcNow;
                        await taskStore.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                        await traceStore.AppendAsync(
                            snapshot.RootSessionId,
                            snapshot.TaskId,
                            new TeamTraceEvent { Type = "task.failed", Message = snapshot.Error },
                            CancellationToken.None).ConfigureAwait(false);
                        return await FinishRunAsync(snapshot, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }

                    // Always rebuild follow-up from latest disk state after the first kickoff/resume.
                    if (!useInitialKickoff)
                    {
                        leaderKickoff = emptyStopNudgePending
                            ? BuildLeaderEmptyStopNudge(snapshot, reportedToLeader)
                            : BuildLeaderFollowUp(snapshot, reportedToLeader);
                        emptyStopNudgePending = false;
                    }
                }

                await RunLeaderTurnAsync(
                        rootSessionId,
                        taskId,
                        leader,
                        leaderSessionId,
                        leaderKickoff,
                        metricsAcc,
                        cancellationToken,
                        progress)
                    .ConfigureAwait(false);

                leaderTurns++;
                useInitialKickoff = false;
                pauseNewWorkersForLeader = false;

                using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
                {
                    snapshot = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false)
                        ?? snapshot;
                    if (TeamWorkerHelpers.IsTerminal(snapshot.Status) || snapshot.Status == TeamTaskStatus.AwaitingHuman)
                    {
                        return await FinishRunAsync(snapshot, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }

                    if (TryApplyRepairExhaustedEscalation(snapshot))
                    {
                        await taskStore.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                        await AppendAwaitingHumanTraceAsync(snapshot).ConfigureAwait(false);
                        return await FinishRunAsync(snapshot, runStartedAt, leaderTurns, metricsAcc)
                            .ConfigureAwait(false);
                    }

                    // Empty-stop safety: if Leader ended with actionable Ready/Failed and nothing in flight,
                    // inject a stronger nudge turn instead of Incomplete Failed immediately.
                    if (emptyStopNudgesUsed < maxEmptyNudges
                        && snapshot.Status == TeamTaskStatus.Running
                        && string.IsNullOrWhiteSpace(snapshot.FinalResult)
                        && HasActionableReadyOrFailed(snapshot)
                        && !snapshot.SubTasks.Any(s =>
                            s.Status is TeamSubTaskStatus.Queued or TeamSubTaskStatus.Running))
                    {
                        emptyStopNudgesUsed++;
                        needsLeader = true;
                        emptyStopNudgePending = true;
                    }
                    else
                    {
                        needsLeader = false;
                    }
                }
            }

            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await DrainInFlightAsync(inFlight, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var cancelled = await CancelTaskAsync(rootSessionId, taskId).ConfigureAwait(false);
            return await FinishRunAsync(cancelled, runStartedAt, leaderTurns, metricsAcc).ConfigureAwait(false);
        }
    }

    private static async Task<WorkerRunResult> WaitForAnyWorkerAsync(
        IEnumerable<Task<WorkerRunResult>> workers,
        CancellationToken cancellationToken)
    {
        var whenAny = Task.WhenAny(workers);
        var completed = await whenAny.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await completed.ConfigureAwait(false);
    }

    private static async Task DrainInFlightAsync(
        Dictionary<string, Task<WorkerRunResult>> inFlight,
        TimeSpan timeout)
    {
        if (inFlight.Count == 0)
        {
            return;
        }

        try
        {
            var all = Task.WhenAll(inFlight.Values.ToArray());
            await Task.WhenAny(all, Task.Delay(timeout)).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort: give workers a brief window to observe cancel before we mark Cancelled.
        }

        inFlight.Clear();
    }

    private async Task RunLeaderTurnAsync(
        string rootSessionId,
        string taskId,
        AgentProfile leader,
        string leaderSessionId,
        string kickoff,
        RunMetricsAccumulator metricsAcc,
        CancellationToken cancellationToken,
        IProgress<TeamRunProgress>? progress)
    {
        TeamTask task;
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false))
        {
            task = await taskStore.GetAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Team task '{taskId}' not found.");
        }

        using (TeamTaskExecutionScope.Enter(task))
        {
            var outcome = await memberExecutor.ExecuteAsync(
                task,
                leader,
                leaderSessionId,
                kickoff,
                isLeader: true,
                cancellationToken).ConfigureAwait(false);
            metricsAcc.AddUsage(outcome);

            using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
            {
                var latest = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false)
                    ?? task;
                var scoped = TeamTaskExecutionScope.Current?.Task ?? task;
                MergeLeaderMutations(latest, scoped);

                // Leader text Ok is secondary to tool side effects (dispatch / ask_user / submit).
                if (!outcome.Ok && !LeaderTurnHasUsefulSideEffects(latest))
                {
                    latest.Status = TeamTaskStatus.Failed;
                    latest.Error = outcome.Error ?? outcome.ResponseText;
                    latest.CompletedAt = DateTimeOffset.UtcNow;
                    await taskStore.SaveAsync(latest, CancellationToken.None).ConfigureAwait(false);
                    await traceStore.AppendAsync(
                        latest.RootSessionId,
                        latest.TaskId,
                        new TeamTraceEvent { Type = "task.failed", Message = latest.Error },
                        CancellationToken.None).ConfigureAwait(false);
                    ReportProgress(progress, new TeamRunProgress
                    {
                        Kind = TeamRunProgressKind.LeaderTurnCompleted,
                        RootSessionId = rootSessionId,
                        TaskId = taskId,
                        Title = "Leader",
                        ProfileId = leader.Id,
                        StatusLabel = "Failed",
                        ResponseText = outcome.ResponseText,
                        Error = latest.Error
                    });
                    return;
                }

                if (!outcome.Ok)
                {
                    await traceStore.AppendAsync(
                        latest.RootSessionId,
                        latest.TaskId,
                        new TeamTraceEvent
                        {
                            Type = "leader.parse_ignored",
                            NodeId = "leader",
                            Message = outcome.Error ?? "Leader text non-success; keeping tool side effects."
                        },
                        CancellationToken.None).ConfigureAwait(false);
                }

                await taskStore.SaveAsync(latest, CancellationToken.None).ConfigureAwait(false);
                ReportProgress(progress, new TeamRunProgress
                {
                    Kind = TeamRunProgressKind.LeaderTurnCompleted,
                    RootSessionId = rootSessionId,
                    TaskId = taskId,
                    Title = "Leader",
                    ProfileId = leader.Id,
                    StatusLabel = latest.Status == TeamTaskStatus.AwaitingHuman
                        ? "AwaitingHuman"
                        : latest.Status == TeamTaskStatus.Succeeded ? "Succeeded" : "Running",
                    ResponseText = string.IsNullOrWhiteSpace(latest.FinalResult)
                        ? outcome.ResponseText
                        : latest.FinalResult!
                });
            }
        }
    }

    private static bool LeaderTurnHasUsefulSideEffects(TeamTask task) =>
        task.Status == TeamTaskStatus.AwaitingHuman
        || (task.Status == TeamTaskStatus.Succeeded && !string.IsNullOrWhiteSpace(task.FinalResult))
        || task.SubTasks.Any(s =>
            s.Status is TeamSubTaskStatus.Queued
                or TeamSubTaskStatus.Ready
                or TeamSubTaskStatus.Running
                or TeamSubTaskStatus.Pending);

    private static void MergeLeaderMutations(TeamTask disk, TeamTask scoped)
    {
        if (scoped.Status is TeamTaskStatus.Succeeded or TeamTaskStatus.AwaitingHuman or TeamTaskStatus.Failed)
        {
            disk.Status = scoped.Status;
        }

        if (!string.IsNullOrWhiteSpace(scoped.FinalResult))
        {
            disk.FinalResult = scoped.FinalResult;
            disk.CompletedAt = scoped.CompletedAt ?? disk.CompletedAt;
        }

        disk.PendingHumanQuestion = scoped.PendingHumanQuestion;
        disk.RepairRoundsUsed = Math.Max(disk.RepairRoundsUsed, scoped.RepairRoundsUsed);
        if (!string.IsNullOrWhiteSpace(scoped.Error) && disk.Status == TeamTaskStatus.Failed)
        {
            disk.Error = scoped.Error;
        }

        foreach (var scopedSub in scoped.SubTasks)
        {
            var diskSub = disk.SubTasks.FirstOrDefault(s =>
                string.Equals(s.Id, scopedSub.Id, StringComparison.OrdinalIgnoreCase));
            if (diskSub is null)
            {
                disk.SubTasks.Add(CloneSub(scopedSub));
                continue;
            }

            // Never let a stale Leader snapshot rewind terminal / running workers.
            if (IsProtectedWorkerStatus(diskSub.Status) && IsLeaderQueueStatus(scopedSub.Status))
            {
                continue;
            }

            if (scopedSub.Status is TeamSubTaskStatus.Queued
                or TeamSubTaskStatus.Ready
                or TeamSubTaskStatus.Pending
                or TeamSubTaskStatus.WaitingRedispatch)
            {
                diskSub.Status = scopedSub.Status;
            }

            diskSub.Title = scopedSub.Title;
            diskSub.Handoff = scopedSub.Handoff;
            diskSub.Facts = scopedSub.Facts;
            diskSub.Constraints = scopedSub.Constraints;
            diskSub.AcceptanceCriteria = scopedSub.AcceptanceCriteria;
            diskSub.ArtifactRefs = scopedSub.ArtifactRefs.ToList();
            diskSub.DependsOn = scopedSub.DependsOn.ToList();
            diskSub.WriteScope = scopedSub.WriteScope.ToList();
            diskSub.AutoDispatch = scopedSub.AutoDispatch;
            diskSub.ContinueSession = scopedSub.ContinueSession;
            diskSub.Iteration = scopedSub.Iteration;
            if (!string.IsNullOrWhiteSpace(scopedSub.PrevFindings))
            {
                diskSub.PrevFindings = scopedSub.PrevFindings;
            }
#pragma warning disable CS0618
            diskSub.MaxIterations = scopedSub.MaxIterations;
#pragma warning restore CS0618
            diskSub.RedispatchReason = scopedSub.RedispatchReason;
            if (scopedSub.Status == TeamSubTaskStatus.Queued
                && !string.IsNullOrWhiteSpace(scopedSub.MemberSessionId))
            {
                diskSub.MemberSessionId = scopedSub.MemberSessionId;
            }
            else
            {
                diskSub.MemberSessionId ??= scopedSub.MemberSessionId;
            }

            diskSub.AssigneeProfileId = scopedSub.AssigneeProfileId;
            if (!string.IsNullOrWhiteSpace(scopedSub.PrevResultSummary))
            {
                diskSub.PrevResultSummary = scopedSub.PrevResultSummary;
            }
        }
    }

    private static TeamSubTask CloneSub(TeamSubTask s) => new()
    {
        Id = s.Id,
        Title = s.Title,
        AssigneeProfileId = s.AssigneeProfileId,
        MemberSessionId = s.MemberSessionId,
        DependsOn = s.DependsOn.ToList(),
        WriteScope = s.WriteScope.ToList(),
        AutoDispatch = s.AutoDispatch,
        ContinueSession = s.ContinueSession,
        Status = s.Status,
        Handoff = s.Handoff,
        Facts = s.Facts,
        Constraints = s.Constraints,
        AcceptanceCriteria = s.AcceptanceCriteria,
        ArtifactRefs = s.ArtifactRefs.ToList(),
        Iteration = s.Iteration,
#pragma warning disable CS0618
        MaxIterations = s.MaxIterations,
#pragma warning restore CS0618
        RedispatchReason = s.RedispatchReason,
        PrevResultSummary = s.PrevResultSummary,
        PrevFindings = s.PrevFindings,
        Result = s.Result,
        Error = s.Error,
        StartedAt = s.StartedAt,
        CompletedAt = s.CompletedAt
    };

    private async Task<TeamTask> FinalizeIfIncompleteCoreAsync(TeamTask task)
    {
        if (task.Status == TeamTaskStatus.Running && string.IsNullOrWhiteSpace(task.FinalResult))
        {
            TeamWorkerHelpers.CancelUnreachablePending(task, "cancelled at finalize: dependency never succeeded");
            if (task.SubTasks.Count > 0
                && task.SubTasks.All(s => TeamWorkerHelpers.IsWorkerFinished(s.Status)))
            {
                task.FinalResult = AggregateResults(task);
                task.Status = task.SubTasks.Any(s => s.Status == TeamSubTaskStatus.Failed)
                    ? TeamTaskStatus.Failed
                    : TeamTaskStatus.Succeeded;
                task.CompletedAt = DateTimeOffset.UtcNow;
            }
            else if (task.SubTasks.Any(s =>
                         s.Status is TeamSubTaskStatus.Ready or TeamSubTaskStatus.Pending or TeamSubTaskStatus.Queued))
            {
                task.Status = TeamTaskStatus.Failed;
                task.Error = "Incomplete: Leader finished with pending/ready work and no workers running.";
                task.CompletedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                task.Status = TeamTaskStatus.Failed;
                task.Error = "Incomplete: Leader did not submit a final result.";
                task.CompletedAt = DateTimeOffset.UtcNow;
            }

            await taskStore.SaveAsync(task, CancellationToken.None).ConfigureAwait(false);
        }

        return task;
    }

    private async Task<TeamDefinition?> LoadTeamForTaskAsync(
        string rootSessionId,
        string taskId,
        CancellationToken cancellationToken)
    {
        var task = await taskStore.GetAsync(rootSessionId, taskId, cancellationToken).ConfigureAwait(false);
        if (task is null)
        {
            return null;
        }

        return await teamStore.GetAsync(task.TeamId, cancellationToken).ConfigureAwait(false);
    }

    private int ResolveMaxParallel(TeamDefinition? team)
    {
        var fromSettings = Math.Max(1, settings.Teams.MaxParallelWorkers);
        var fromTeam = team?.MaxParallelWorkers ?? 0;
        if (fromTeam <= 0)
        {
            return fromSettings;
        }

        return Math.Max(1, Math.Min(fromTeam, fromSettings));
    }

    private async Task<Task<WorkerRunResult>?> TryStartWorkerAsync(
        TeamTask task,
        TeamSubTask sub,
        CancellationToken cancellationToken)
    {
        var profile = await profileStore.GetAsync(sub.AssigneeProfileId, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            sub.Status = TeamSubTaskStatus.Failed;
            sub.Error = "profile missing";
            sub.CompletedAt = DateTimeOffset.UtcNow;
            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = "worker.failed",
                    NodeId = sub.Id,
                    SubTaskId = sub.Id,
                    Message = "profile missing"
                },
                cancellationToken).ConfigureAwait(false);
            return null;
        }

        sub.MemberSessionId ??= TeamWorkerHelpers.NewMemberSessionId();
        sub.Status = TeamSubTaskStatus.Running;
        sub.StartedAt ??= DateTimeOffset.UtcNow;
        sub.CompletedAt = null;

        await traceStore.AppendAsync(
            task.RootSessionId,
            task.TaskId,
            new TeamTraceEvent
            {
                Type = string.IsNullOrWhiteSpace(sub.RedispatchReason) ? "worker.dispatch" : "worker.redispatch",
                NodeId = sub.Id,
                FromNodeId = "leader",
                ToNodeId = sub.Id,
                ProfileId = profile.Id,
                SubTaskId = sub.Id,
                Iteration = sub.Iteration,
                Message = sub.RedispatchReason
            },
            cancellationToken).ConfigureAwait(false);

        var message = TeamWorkerHelpers.BuildWorkerMessage(task, sub);
        var memberSessionId = sub.MemberSessionId!;
        var subId = sub.Id;
        var profileId = profile.Id;
        var iteration = sub.Iteration;
        var taskForExec = task;
        var timeoutSeconds = Math.Max(30, settings.Teams.WorkerRunTimeoutSeconds);
        var rootId = task.RootSessionId;
        var taskIdForWorker = task.TaskId;
        var workerCts = TeamWorkerCancellation.Register(rootId, taskIdForWorker, subId, cancellationToken);

        return Task.Run(async () =>
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(workerCts.Token);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                try
                {
                    var outcome = await memberExecutor.ExecuteAsync(
                        taskForExec,
                        profile,
                        memberSessionId,
                        message,
                        isLeader: false,
                        timeoutCts.Token).ConfigureAwait(false);
                    return new WorkerRunResult(subId, profileId, iteration, outcome);
                }
                catch (OperationCanceledException) when (
                    cancellationToken.IsCancellationRequested || workerCts.IsCancellationRequested)
                {
                    return new WorkerRunResult(
                        subId,
                        profileId,
                        iteration,
                        TeamMemberRunOutcome.Fail("cancelled"),
                        Cancelled: true);
                }
                catch (OperationCanceledException)
                {
                    return new WorkerRunResult(
                        subId,
                        profileId,
                        iteration,
                        TeamMemberRunOutcome.Fail($"Worker timed out after {timeoutSeconds}s"),
                        TimedOut: true);
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Worker run crashed sub={SubTaskId}", subId);
                    return new WorkerRunResult(subId, profileId, iteration, TeamMemberRunOutcome.Fail(ex.Message));
                }
            }
            finally
            {
                TeamWorkerCancellation.Unregister(rootId, taskIdForWorker, subId);
            }
        }, cancellationToken);
    }

    private async Task ApplyWorkerResultAsync(
        string rootSessionId,
        string taskId,
        WorkerRunResult result,
        IProgress<TeamRunProgress>? progress,
        RunMetricsAccumulator metricsAcc)
    {
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Team task '{taskId}' not found.");
            var sub = task.SubTasks.FirstOrDefault(s =>
                string.Equals(s.Id, result.SubTaskId, StringComparison.OrdinalIgnoreCase));
            if (sub is null)
            {
                return;
            }

            metricsAcc.WorkerRuns++;
            metricsAcc.AddUsage(result.Outcome);
            metricsAcc.ResultNudgeCount += Math.Max(0, result.Outcome.ResultNudgeCount);
            if (result.Outcome.SynthesizedNeedsLeader)
            {
                metricsAcc.ResultInvalidCount++;
            }

            if (result.Outcome.UsedReportTool)
            {
                metricsAcc.ReportToolCount++;
            }

            if (result.Outcome.HitToolRoundCap)
            {
                metricsAcc.WorkerToolRoundCapHits++;
            }

            sub.CompletedAt = DateTimeOffset.UtcNow;
            TeamRunProgressKind kind;
            if (result.Cancelled)
            {
                sub.Status = TeamSubTaskStatus.Cancelled;
                sub.Error = "cancelled";
                kind = TeamRunProgressKind.WorkerCancelled;
            }
            else if (result.TimedOut)
            {
                sub.Status = TeamSubTaskStatus.Failed;
                sub.Error = result.Outcome.Error ?? "worker timed out";
                kind = TeamRunProgressKind.WorkerFailed;
            }
            else if (result.Outcome.Ok)
            {
                sub.Status = TeamSubTaskStatus.Succeeded;
                sub.Result = result.Outcome.ResponseText;
                sub.PrevResultSummary = TeamWorkerHelpers.Truncate(result.Outcome.ResponseText, 1200);
                sub.Error = null;
                kind = TeamRunProgressKind.WorkerCompleted;
            }
            else
            {
                sub.Status = TeamSubTaskStatus.Failed;
                kind = TeamRunProgressKind.WorkerFailed;
                // Keep full worker text when present so Leader can collect verification findings.
                if (!string.IsNullOrWhiteSpace(result.Outcome.ResponseText)
                    && !string.Equals(
                        result.Outcome.ResponseText,
                        result.Outcome.Error,
                        StringComparison.Ordinal))
                {
                    sub.Result = result.Outcome.ResponseText;
                    sub.PrevResultSummary = TeamWorkerHelpers.Truncate(result.Outcome.ResponseText, 1200);
                }

                sub.Error = result.Outcome.Error ?? result.Outcome.ResponseText;
            }

            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = result.Cancelled
                        ? "worker.cancelled"
                        : result.Outcome.Ok ? "worker.completed" : "worker.failed",
                    NodeId = sub.Id,
                    ProfileId = result.ProfileId,
                    SubTaskId = sub.Id,
                    Iteration = result.Iteration,
                    Message = TeamWorkerHelpers.Truncate(result.Outcome.ResponseText)
                },
                CancellationToken.None).ConfigureAwait(false);

            if (settings.Teams.AutoWriteTeamMemory && !result.Cancelled)
            {
                try
                {
                    var parsed = TeamMemberResultParser.Parse(result.Outcome.ResponseText);
                    var keyPrefix = result.Outcome.Ok ? "subtask" : "verify";
                    var key = $"{keyPrefix}:{sub.Id}:result";
                    if (!result.Outcome.Ok && parsed.Status == TeamMemberResultStatus.Failed)
                    {
                        key = $"verify:{sub.Id}:findings";
                    }

                    await memoryStore.PutAsync(
                        task.RootSessionId,
                        task.TaskId,
                        new TeamMemoryEntry
                        {
                            Key = key,
                            Content = TeamWorkerHelpers.Truncate(
                                result.Outcome.ResponseText ?? result.Outcome.Error,
                                ITeamMemoryStore.MaxContentChars),
                            Tags = result.Outcome.Ok
                                ? ["subtask", "result", "auto"]
                                : ["subtask", "failed", "auto"],
                            AuthorProfileId = result.ProfileId
                        },
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warning(
                        "Failed to auto-write team memory for {SubTaskId}: {Message}",
                        sub.Id,
                        ex.Message);
                }
            }

            var autoQueued = TeamWorkerHelpers.RefreshReady(task);
            await taskStore.SaveAsync(task, CancellationToken.None).ConfigureAwait(false);
            await TraceAutoQueuedAsync(task, autoQueued).ConfigureAwait(false);

            var responseText = !string.IsNullOrWhiteSpace(sub.Result)
                ? sub.Result!
                : result.Outcome.ResponseText;
            if (string.IsNullOrWhiteSpace(responseText) && !string.IsNullOrWhiteSpace(sub.Error))
            {
                responseText = sub.Error!;
            }

            ReportProgress(progress, new TeamRunProgress
            {
                Kind = kind,
                RootSessionId = rootSessionId,
                TaskId = taskId,
                SubTaskId = sub.Id,
                Title = string.IsNullOrWhiteSpace(sub.Title) ? sub.Id : sub.Title,
                ProfileId = result.ProfileId ?? sub.AssigneeProfileId,
                Iteration = result.Iteration > 0 ? result.Iteration : sub.Iteration,
                StatusLabel = sub.Status.ToString(),
                ResponseText = responseText ?? "",
                Error = sub.Error
            });
        }
    }

    private async Task TraceAutoQueuedAsync(TeamTask task, IReadOnlyList<TeamSubTask> autoQueued)
    {
        foreach (var sub in autoQueued)
        {
            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = "worker.queued",
                    NodeId = sub.Id,
                    FromNodeId = sub.DependsOn.LastOrDefault() ?? "leader",
                    ToNodeId = sub.Id,
                    ProfileId = sub.AssigneeProfileId,
                    SubTaskId = sub.Id,
                    Iteration = sub.Iteration,
                    Message = "auto-dispatched: dependencies succeeded"
                },
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void ReportProgress(IProgress<TeamRunProgress>? progress, TeamRunProgress update)
    {
        try
        {
            progress?.Report(update);
        }
        catch
        {
            // Chat UI progress must never fail the Team run.
        }
    }

    private async Task<TeamTask> CancelTaskAsync(string rootSessionId, string taskId)
    {
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false)
                ?? new TeamTask { RootSessionId = rootSessionId, TaskId = taskId };
            task.Status = TeamTaskStatus.Cancelled;
            task.Error = "cancelled";
            task.CompletedAt = DateTimeOffset.UtcNow;
            foreach (var sub in task.SubTasks.Where(s => !TeamWorkerHelpers.IsWorkerFinished(s.Status)))
            {
                sub.Status = TeamSubTaskStatus.Cancelled;
                sub.Error = "cancelled";
                sub.CompletedAt = DateTimeOffset.UtcNow;
                await traceStore.AppendAsync(
                    task.RootSessionId,
                    task.TaskId,
                    new TeamTraceEvent
                    {
                        Type = "worker.cancelled",
                        NodeId = sub.Id,
                        SubTaskId = sub.Id,
                        Message = "cancelled by user"
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }

            await taskStore.SaveAsync(task, CancellationToken.None).ConfigureAwait(false);
            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent { Type = "task.cancelled", Message = "cancelled by user" },
                CancellationToken.None).ConfigureAwait(false);
            return task;
        }
    }

    private async Task SaveLockedAsync(TeamTask task, CancellationToken cancellationToken)
    {
        using (await TeamTaskLock.AcquireAsync(task.RootSessionId, task.TaskId, cancellationToken).ConfigureAwait(false))
        {
            await taskStore.SaveAsync(task, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> BuildLeaderKickoffAsync(TeamTask task, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"--- TeamTask boundary: {task.TaskId} ---");
        sb.AppendLine("Organize the team to complete this goal.");
        sb.AppendLine(task.Goal);
        sb.AppendLine();
        sb.AppendLine(
            "This Leader conversation is shared for the Team inside this Chat session — "
            + "treat prior turns in this thread as continuous context.");
        sb.AppendLine(
            $"New Team Task id={task.TaskId}. Subtasks and team_memory start empty for this task "
            + "(do not assume prior-task blackboard keys still exist).");
        AppendChatSessionContext(sb, await TryLoadRootSessionAsync(task.RootSessionId, cancellationToken).ConfigureAwait(false));
        sb.AppendLine("Scheduling policy (important):");
        sb.AppendLine("- Workers are a capability pool — do NOT start every Worker by default.");
        sb.AppendLine("- Choose only the Workers whose skills match this goal; start with the smallest useful set (often 1).");
        sb.AppendLine("- After results return, decide the next Worker(s) yourself (or redispatch / ask_user / submit).");
        sb.AppendLine("- Prefer sequential waves when later work depends on earlier findings; parallelize only independent slices.");
        sb.AppendLine();
        sb.AppendLine("Recommended flow:");
        sb.AppendLine("1) team_list_members — inspect the pool (tools, can_run_commands)");
        sb.AppendLine(
            "2) When the steps are known up front, use ONE team_plan call: entries reference each other by key in "
            + "depends_on, dependents start automatically when their dependencies succeed (no Leader turn needed). "
            + "Otherwise team_create_subtask + team_dispatch for just the next Worker.");
        sb.AppendLine(
            "3) Parallel Workers share one workspace: give each a write_scope (paths/globs it will modify). "
            + "Overlapping scopes are serialized automatically; never give two parallel Workers the same files.");
        sb.AppendLine("4) STOP — do not poll; the outer loop re-invokes you when workers finish or something needs a decision");
        sb.AppendLine(
            "5) On re-invoke, new results are inlined in the message (use team_collect only for full text); then schedule "
            + "the next Worker, redispatch, cancel obsolete work, ask_user, or team_submit_result");
        sb.AppendLine(
            "You may redispatch / create repair subtasks while repair rounds remain "
            + $"(MaxRepairRounds={Math.Max(1, settings.Teams.MaxRepairRounds)}). There is no per-worker MaxIterations.");
        sb.AppendLine(
            "When creating/redispatching subtasks, always set acceptance_criteria (what done means) "
            + "and optionally artifacts (paths / refs the Worker should use).");
        AppendImplementVerifyWaveHint(sb);
        return sb.ToString();
    }

    internal string BuildLeaderFollowUp(TeamTask task, ISet<string>? reportedToLeader = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Continue the team task. Schedule the next step from results — do not auto-engage idle Workers.");
        sb.AppendLine("Current subtask status:");
        foreach (var sub in task.SubTasks)
        {
            var extra = TeamWorkerHelpers.IsBlockedPending(sub)
                ? $" ({sub.Error}; resumes if that dependency is redispatched and succeeds)"
                : sub.Status == TeamSubTaskStatus.Pending && sub.AutoDispatch
                    ? " (auto-starts when dependencies succeed)"
                    : "";
            sb.AppendLine(
                $"- {sub.Id} [{sub.Status}] attempt={sub.Iteration} {sub.Title}{extra}");
        }

        AppendNewResults(sb, task, reportedToLeader);
        sb.AppendLine();
        sb.AppendLine(
            $"Repair rounds used: {task.RepairRoundsUsed}/{Math.Max(1, settings.Teams.MaxRepairRounds)}");
        var failed = task.SubTasks.Where(s => s.Status == TeamSubTaskStatus.Failed).ToList();
        if (failed.Count > 0)
        {
            sb.AppendLine(
                "One or more subtasks Failed (often verification). Read the findings above, then "
                + "team_redispatch (with handoff findings + acceptance_criteria; the Worker continues its previous session) "
                + "or create a targeted fix subtask + dispatch — while repair rounds remain. Downstream subtasks blocked by the "
                + "failure resume automatically once it succeeds; team_cancel_subtask the ones no longer needed. "
                + "Otherwise team_ask_user or submit an explicit partial/failed FinalResult.");
        }
        else if (task.SubTasks.Any(s => s.Status is TeamSubTaskStatus.Ready or TeamSubTaskStatus.Queued))
        {
            sb.AppendLine("Dispatch remaining Ready/Queued work you intentionally created, then STOP.");
        }
        else if (task.SubTasks.Count == 0)
        {
            sb.AppendLine("No subtasks yet. Pick the smallest useful Worker set for the goal, create + dispatch, then STOP.");
        }
        else
        {
            sb.AppendLine(
                "Review finished work. If the goal is met: team_submit_result (team_collect first only if you need full text). "
                + "If more specialized help is needed: create/dispatch only that Worker. Do not blind-redispatch or fan-out to unused Workers.");
        }

        var verifyFails = task.SubTasks
            .Where(s => !string.IsNullOrWhiteSpace(s.Result))
            .Select(s => (Sub: s, Parsed: TeamMemberResultParser.Parse(s.Result!)))
            .Where(x => string.Equals(x.Parsed.Verdict, "fail", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (verifyFails.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Verification failures (prefer team_redispatch of the implementer with findings):");
            foreach (var item in verifyFails.Take(5))
            {
                sb.AppendLine(
                    $"- {item.Sub.Id} fix_target={item.Parsed.FixTargetSubtaskId ?? "(none)"} "
                    + TeamWorkerHelpers.Truncate(item.Parsed.FindingsSummary, 240));
            }

            sb.AppendLine(
                "You may team_cancel_subtask on obsolete Pending/Ready/Queued/Running siblings while repairing.");
        }

        AppendImplementVerifyWaveHint(sb);
        return sb.ToString();
    }

    private const int NewResultsTotalChars = 8000;
    private const int NewResultMinChars = 500;

    /// <summary>
    /// Inline results that finished since the Leader's last turn so it can decide without a
    /// team_collect round-trip. Marks them as reported.
    /// </summary>
    private static void AppendNewResults(StringBuilder sb, TeamTask task, ISet<string>? reportedToLeader)
    {
        var fresh = task.SubTasks
            .Where(s => s.Status is TeamSubTaskStatus.Succeeded or TeamSubTaskStatus.Failed)
            .Where(s => reportedToLeader is null || !reportedToLeader.Contains($"{s.Id}#{s.Iteration}"))
            .ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        var perResult = Math.Max(NewResultMinChars, NewResultsTotalChars / fresh.Count);
        sb.AppendLine();
        sb.AppendLine("New results since your last turn (truncated; team_collect for full text):");
        foreach (var sub in fresh)
        {
            sb.AppendLine($"### {sub.Id} · {sub.Title} [{sub.Status}] attempt={sub.Iteration}");
            sb.AppendLine(TeamWorkerHelpers.Clip(sub.Result ?? sub.Error ?? "(no result text)", perResult));
            if (sub.ArtifactRefs is { Count: > 0 })
            {
                sb.AppendLine("artifacts: " + string.Join(", ", sub.ArtifactRefs));
            }

            reportedToLeader?.Add($"{sub.Id}#{sub.Iteration}");
        }
    }

    private void AppendImplementVerifyWaveHint(StringBuilder sb)
    {
        if (!settings.Teams.SuggestImplementVerifyWave)
        {
            return;
        }

        sb.AppendLine();
        sb.AppendLine("Implement → Verify wave (suggested for code-change goals; skip for pure Q&A / research):");
        sb.AppendLine("- First wave: dispatch an implement Worker with clear acceptance_criteria.");
        sb.AppendLine("- Second wave: dispatch or reuse a verify Worker against those criteria / artifacts.");
        sb.AppendLine(
            "- On verify verdict: fail, prefer team_redispatch of the original implementer with findings "
            + "(and updated acceptance_criteria) before opening unrelated Workers.");
    }

    private string BuildLeaderEmptyStopNudge(TeamTask task, ISet<string>? reportedToLeader)
    {
        var sb = new StringBuilder();
        sb.AppendLine("URGENT: you stopped without dispatching / redistributing / submitting, but actionable work remains.");
        sb.AppendLine(
            "You MUST call one of: team_dispatch, team_redispatch, team_create_subtask+team_dispatch, "
            + "team_cancel_subtask, team_submit_result, or team_ask_user.");
        sb.AppendLine("Do not reply with text only.");
        sb.AppendLine();
        sb.AppendLine(BuildLeaderFollowUp(task, reportedToLeader));
        return sb.ToString();
    }

    private static bool HasActionableReadyOrFailed(TeamTask task) =>
        task.SubTasks.Any(s => s.Status is TeamSubTaskStatus.Ready or TeamSubTaskStatus.Failed);

    private async Task<string> BuildLeaderResumeAsync(
        TeamTask task,
        string humanAnswer,
        ISet<string> reportedToLeader,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The human answered your question. Continue the team task.");
        sb.AppendLine("Human answer:");
        sb.AppendLine(humanAnswer.Trim());
        sb.AppendLine();
        AppendChatSessionContext(sb, await TryLoadRootSessionAsync(task.RootSessionId, cancellationToken).ConfigureAwait(false));
        sb.AppendLine(BuildLeaderFollowUp(task, reportedToLeader));
        return sb.ToString();
    }

    private async Task<AgentSession?> TryLoadRootSessionAsync(string rootSessionId, CancellationToken cancellationToken)
    {
        try
        {
            return await storage.LoadSessionAsync(rootSessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning("Failed loading Chat session for Team kickoff context: {Error}", ex.Message);
            return null;
        }
    }

    private static void AppendChatSessionContext(StringBuilder sb, AgentSession? rootSession)
    {
        if (rootSession?.Messages is not { Count: > 0 })
        {
            return;
        }

        // Keep a short tail of Chat turns so multi-wave Teams stays aligned with the user thread.
        const int maxMessages = 8;
        const int maxCharsPerMessage = 600;
        var recent = rootSession.Messages
            .Where(m => m.Role is MessageRole.User or MessageRole.Assistant)
            .Where(m => !string.IsNullOrWhiteSpace(m.Content))
            .Where(m => !m.Content.TrimStart().StartsWith("### Teams ·", StringComparison.Ordinal))
            .TakeLast(maxMessages)
            .ToList();
        if (recent.Count == 0)
        {
            return;
        }

        sb.AppendLine("Recent Chat session context (same conversation; stay consistent with it):");
        foreach (var message in recent)
        {
            var role = message.Role == MessageRole.User ? "user" : "assistant";
            var text = TeamWorkerHelpers.Truncate(message.Content, maxCharsPerMessage);
            sb.AppendLine($"- [{role}] {text}");
        }

        sb.AppendLine();
    }

    private static string AggregateResults(TeamTask task)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Team result for: {task.Goal}");
        foreach (var sub in task.SubTasks)
        {
            sb.AppendLine();
            sb.AppendLine($"### {sub.Title} ({sub.Status})");
            sb.AppendLine(TeamWorkerHelpers.Truncate(sub.Result ?? sub.Error ?? "(empty)", 1200));
        }

        return sb.ToString();
    }

    private static bool IsProtectedWorkerStatus(TeamSubTaskStatus status) =>
        status is TeamSubTaskStatus.Succeeded
            or TeamSubTaskStatus.Failed
            or TeamSubTaskStatus.Cancelled
            or TeamSubTaskStatus.Running;

    private static bool IsLeaderQueueStatus(TeamSubTaskStatus status) =>
        status is TeamSubTaskStatus.Queued
            or TeamSubTaskStatus.Ready
            or TeamSubTaskStatus.Pending
            or TeamSubTaskStatus.WaitingRedispatch;

    private sealed record WorkerRunResult(
        string SubTaskId,
        string ProfileId,
        int Iteration,
        TeamMemberRunOutcome Outcome,
        bool Cancelled = false,
        bool TimedOut = false);

    private sealed class RunMetricsAccumulator
    {
        public int WorkerRuns { get; set; }

        public int ResultInvalidCount { get; set; }

        public int ResultNudgeCount { get; set; }

        public int ReportToolCount { get; set; }

        public int MaxParallelObserved { get; set; }

        public bool TimedOut { get; set; }

        public int WorkerToolRoundCapHits { get; set; }

        public int PromptTokens { get; set; }

        public int CompletionTokens { get; set; }

        public void AddUsage(TeamMemberRunOutcome outcome)
        {
            PromptTokens += Math.Max(0, outcome.PromptTokens);
            CompletionTokens += Math.Max(0, outcome.CompletionTokens);
        }
    }

    private static bool RequiresImmediateLeader(WorkerRunResult finished)
    {
        if (finished.Cancelled || finished.TimedOut || !finished.Outcome.Ok)
        {
            return true;
        }

        if (finished.Outcome.SynthesizedNeedsLeader)
        {
            return true;
        }

        var parsed = TeamMemberResultParser.Parse(finished.Outcome.ResponseText ?? "");
        return string.Equals(parsed.Verdict, "fail", StringComparison.OrdinalIgnoreCase);
    }

    private int ResolveTaskBudgetSeconds(TeamDefinition? team)
    {
        var fromSettings = Math.Max(0, settings.Teams.MaxTaskDurationSeconds);
        var fromTeam = team?.MaxTaskDurationSeconds ?? 0;
        if (fromSettings <= 0)
        {
            return Math.Max(0, fromTeam);
        }

        if (fromTeam <= 0)
        {
            return fromSettings;
        }

        return Math.Min(fromSettings, fromTeam);
    }

    private async Task<TeamTask?> TryEscalateBudgetExceededAsync(
        string rootSessionId,
        string taskId,
        DateTimeOffset startedAt,
        int budgetSeconds)
    {
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false);
            if (task is null
                || task.Status == TeamTaskStatus.AwaitingHuman
                || TeamWorkerHelpers.IsTerminal(task.Status))
            {
                return null;
            }

            var elapsed = (long)(DateTimeOffset.UtcNow - startedAt).TotalSeconds;
            var question =
                $"Task budget exceeded ({elapsed}s >= {budgetSeconds}s). "
                + "Use team_collect / team_memory on resume, then submit partial/failed, redispatch, or give new instructions.";
            TeamToolHelpers.ApplyAwaitingHuman(task, question);
            await taskStore.SaveAsync(task, CancellationToken.None).ConfigureAwait(false);
            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = "task.budget_exceeded",
                    NodeId = "auto",
                    Message = $"elapsedSec={elapsed}; budgetSec={budgetSeconds}"
                },
                CancellationToken.None).ConfigureAwait(false);
            await AppendAwaitingHumanTraceAsync(task).ConfigureAwait(false);
            return task;
        }
    }

    private async Task<TeamTask> FinishRunAsync(
        TeamTask task,
        DateTimeOffset startedAt,
        int leaderTurns,
        RunMetricsAccumulator acc)
    {
        TeamFileLeaseRegistry.ReleaseTask(task.RootSessionId, task.TaskId);
        await WriteMetricsAsync(task, startedAt, leaderTurns, acc).ConfigureAwait(false);
        return task;
    }

    private async Task WriteMetricsAsync(
        TeamTask task,
        DateTimeOffset startedAt,
        int leaderTurns,
        RunMetricsAccumulator acc)
    {
        try
        {
            var completedAt = DateTimeOffset.UtcNow;
            var metrics = new TeamTaskMetrics
            {
                TaskId = task.TaskId,
                RootSessionId = task.RootSessionId,
                Status = task.Status.ToString(),
                LeaderTurns = leaderTurns,
                RepairRoundsUsed = task.RepairRoundsUsed,
                WorkerRuns = acc.WorkerRuns,
                SucceededSubtasks = task.SubTasks.Count(s => s.Status == TeamSubTaskStatus.Succeeded),
                FailedSubtasks = task.SubTasks.Count(s => s.Status == TeamSubTaskStatus.Failed),
                CancelledSubtasks = task.SubTasks.Count(s => s.Status == TeamSubTaskStatus.Cancelled),
                ResultInvalidCount = acc.ResultInvalidCount,
                ResultNudgeCount = acc.ResultNudgeCount,
                ReportToolCount = acc.ReportToolCount,
                MaxParallelObserved = acc.MaxParallelObserved,
                TimedOut = acc.TimedOut,
                WorkerToolRoundCapHits = acc.WorkerToolRoundCapHits,
                PromptTokens = acc.PromptTokens,
                CompletionTokens = acc.CompletionTokens,
                DurationMs = Math.Max(0, (long)(completedAt - startedAt).TotalMilliseconds),
                StartedAt = startedAt,
                CompletedAt = completedAt
            };

            var dir = taskStore.ResolveTaskDirectory(task.RootSessionId, task.TaskId);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "metrics.json");
            await jsonFileStore.SaveAsync(path, metrics, CancellationToken.None).ConfigureAwait(false);
            await traceStore.AppendAsync(
                task.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = "task.metrics",
                    Message = JsonSerializer.Serialize(new
                    {
                        metrics.LeaderTurns,
                        metrics.WorkerRuns,
                        metrics.ResultInvalidCount,
                        metrics.ResultNudgeCount,
                        metrics.PromptTokens,
                        metrics.CompletionTokens,
                        metrics.DurationMs,
                        metrics.Status
                    })
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning("Failed to write team metrics for {TaskId}: {Message}", task.TaskId, ex.Message);
        }
    }

    private async Task<bool> ShouldAutoEscalateRepairExhaustedAsync(string rootSessionId, string taskId)
    {
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false);
            return task is not null && MeetsRepairExhaustedEscalation(task);
        }
    }

    private bool TryApplyRepairExhaustedEscalation(TeamTask task)
    {
        if (!MeetsRepairExhaustedEscalation(task))
        {
            return false;
        }

        TeamToolHelpers.ApplyAwaitingHuman(task, BuildRepairExhaustedQuestion(task));
        return true;
    }

    private bool MeetsRepairExhaustedEscalation(TeamTask task)
    {
        if (task.Status == TeamTaskStatus.AwaitingHuman || TeamWorkerHelpers.IsTerminal(task.Status))
        {
            return false;
        }

        var maxRepair = Math.Max(1, settings.Teams.MaxRepairRounds);
        if (task.RepairRoundsUsed < maxRepair)
        {
            return false;
        }

        if (!task.SubTasks.Any(s => s.Status == TeamSubTaskStatus.Failed))
        {
            return false;
        }

        return !task.SubTasks.Any(s =>
            s.Status is TeamSubTaskStatus.Queued or TeamSubTaskStatus.Running);
    }

    private async Task<TeamTask?> TryAutoEscalateToHumanAsync(
        string rootSessionId,
        string taskId,
        string? questionOverride)
    {
        using (await TeamTaskLock.AcquireAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false))
        {
            var task = await taskStore.GetAsync(rootSessionId, taskId, CancellationToken.None).ConfigureAwait(false);
            if (task is null
                || task.Status == TeamTaskStatus.AwaitingHuman
                || TeamWorkerHelpers.IsTerminal(task.Status))
            {
                return null;
            }

            var question = questionOverride;
            if (string.IsNullOrWhiteSpace(question))
            {
                if (!MeetsRepairExhaustedEscalation(task))
                {
                    return null;
                }

                question = BuildRepairExhaustedQuestion(task);
            }

            TeamToolHelpers.ApplyAwaitingHuman(task, question);
            await taskStore.SaveAsync(task, CancellationToken.None).ConfigureAwait(false);
            await AppendAwaitingHumanTraceAsync(task).ConfigureAwait(false);
            return task;
        }
    }

    private async Task AppendAwaitingHumanTraceAsync(TeamTask task)
    {
        await traceStore.AppendAsync(
            task.RootSessionId,
            task.TaskId,
            new TeamTraceEvent
            {
                Type = "task.awaiting_human",
                NodeId = "auto",
                Message = TeamWorkerHelpers.Truncate(task.PendingHumanQuestion, 400)
            },
            CancellationToken.None).ConfigureAwait(false);
    }

    private static string BuildConsecutiveNeedsLeaderQuestion() =>
        "Two Worker runs failed to emit a valid ## Result (synthesized needs_leader). "
        + "Please clarify the next step, accept a partial outcome, or provide guidance. "
        + "Use team_collect on resume to inspect worker findings.";

    private static string BuildRepairExhaustedQuestion(TeamTask task)
    {
        var failed = task.SubTasks
            .Where(s => s.Status == TeamSubTaskStatus.Failed)
            .Select(s =>
                $"- {s.Id} {s.Title}: {TeamWorkerHelpers.Truncate(s.Error ?? s.PrevResultSummary, 200)}")
            .ToList();
        var sb = new StringBuilder();
        sb.AppendLine(
            $"Repair rounds are exhausted ({task.RepairRoundsUsed}). Failed subtasks need a human decision.");
        foreach (var line in failed)
        {
            sb.AppendLine(line);
        }

        sb.AppendLine(
            "On resume: team_collect / team_memory, then submit partial/failed, redispatch if policy allows, or give new instructions.");
        return sb.ToString().TrimEnd();
    }
}
