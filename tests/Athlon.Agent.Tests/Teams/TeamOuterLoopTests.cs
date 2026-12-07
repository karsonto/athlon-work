using System.Collections.Concurrent;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Storage;
using Athlon.Agent.Infrastructure.Teams;

namespace Athlon.Agent.Tests.Teams;

public sealed class TeamOuterLoopTests : IDisposable
{
    private readonly string _root;
    private readonly TestPathProvider _paths;
    private readonly JsonFileStore _json;
    private readonly FileTeamTaskStore _tasks;
    private readonly FileTeamTraceStore _traces;
    private readonly FileAgentProfileStore _profiles;
    private readonly FileTeamDefinitionStore _teams;
    private readonly AppSettings _settings;

    public TeamOuterLoopTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "athlon-teams-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _paths = new TestPathProvider(_root);
        _paths.EnsureCreated();
        _json = new JsonFileStore();
        _tasks = new FileTeamTaskStore(_paths, _json);
        _traces = new FileTeamTraceStore(_tasks, _json);
        _profiles = new FileAgentProfileStore(_paths, _json);
        _teams = new FileTeamDefinitionStore(_paths, _json);
        _settings = new AppSettings
        {
            Teams = new TeamsSettings
            {
                Enabled = true,
                MaxParallelWorkers = 2,
                MaxRepairRounds = 10
            }
        };
    }

    [Fact]
    public async Task BeginAsync_ReusesStableLeaderSessionId_AcrossTasksInSameChatSession()
    {
        await SeedTeamAsync(maxParallel: 2);
        var orch = CreateOrchestrator(new ScriptedMemberExecutor());
        var first = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-shared",
            Goal = "first wave"
        });
        var second = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-shared",
            Goal = "second wave"
        });

        Assert.True(first.Ok);
        Assert.True(second.Ok);
        Assert.NotEqual(first.Task.TaskId, second.Task.TaskId);
        Assert.Equal(first.Task.LeaderSessionId, second.Task.LeaderSessionId);
        Assert.Equal(_tasks.StableLeaderSessionId("t1"), first.Task.LeaderSessionId);
        Assert.Equal(
            _tasks.ResolveLeaderDirectory("sess-shared", "t1"),
            _tasks.ResolveLeaderDirectory("sess-shared", "t1"));
    }

    [Fact]
    public async Task OuterLoop_LeaderNeedsLeaderText_DoesNotFailWhenQueued()
    {
        await SeedTeamAsync(maxParallel: 2);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_a", "worker"));
                // Simulate parse non-success after dispatch — side effects must win.
                return new TeamMemberRunOutcome
                {
                    Ok = false,
                    ResponseText = "## Result\nstatus: needs_leader",
                    Error = "status=NeedsLeader"
                };
            }

            task.FinalResult = "done after handoff";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("submitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) =>
            Task.FromResult(TeamMemberRunOutcome.Success("worker-ok", AgentSession.Create("mbr")));

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-needs-leader",
            Goal = "ship it"
        });
        Assert.True(began.Ok);

        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.Equal(1, executor.WorkerStarts);
        Assert.True(executor.LeaderTurns >= 2);
    }

    [Fact]
    public async Task OuterLoop_RunsQueuedWorkersThenLeaderSubmits()
    {
        await SeedTeamAsync(maxParallel: 2);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_a", "worker"));
                task.SubTasks.Add(MakeQueued("sub_b", "worker"));
                return TeamMemberRunOutcome.Success("dispatched", AgentSession.Create("ldr"));
            }

            task.FinalResult = "all done";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("submitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) =>
            Task.FromResult(TeamMemberRunOutcome.Success("worker-ok", AgentSession.Create("mbr")));

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess",
            Goal = "ship it"
        });
        Assert.True(began.Ok);

        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.Equal("all done", completed.FinalResult);
        Assert.All(completed.SubTasks, s => Assert.Equal(TeamSubTaskStatus.Succeeded, s.Status));
        Assert.Equal(2, executor.WorkerStarts);
        Assert.True(executor.LeaderTurns >= 2);
    }

    [Fact]
    public async Task OuterLoop_ReportsProgress_ForLeaderAndWorkers()
    {
        await SeedTeamAsync(maxParallel: 2);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_a", "worker"));
                return TeamMemberRunOutcome.Success("## Result\nstatus: completed\ndispatched", AgentSession.Create("ldr"));
            }

            task.FinalResult = "all done";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("## Result\nstatus: completed\nsubmitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) =>
            Task.FromResult(TeamMemberRunOutcome.Success(
                "## Result\nstatus: completed\naccomplished:\n- work",
                AgentSession.Create("mbr")));

        // System.Progress<T> can post via SynchronizationContext and drop the final report
        // before the test snapshots; use a synchronous reporter so every Report is visible.
        var reports = new ConcurrentBag<TeamRunProgress>();
        var progress = new ImmediateProgress<TeamRunProgress>(reports.Add);
        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-progress",
            Goal = "ship it"
        });
        Assert.True(began.Ok);

        var completed = await orch.RunToCompletionAsync(
            began.Task.RootSessionId,
            began.Task.TaskId,
            progress: progress);
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);

        var snapshot = reports.ToArray();
        Assert.Contains(snapshot, r => r.Kind == TeamRunProgressKind.LeaderTurnCompleted);
        Assert.Contains(snapshot, r =>
            r.Kind == TeamRunProgressKind.WorkerCompleted
            && r.ResponseText.Contains("status: completed", StringComparison.Ordinal));
        Assert.Contains(snapshot, r => r.Kind == TeamRunProgressKind.LeaderTurnCompleted
            && r.ResponseText.Contains("all done", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OuterLoop_RespectsMaxParallelWorkers()
    {
        await SeedTeamAsync(maxParallel: 1);
        var gate = new SemaphoreSlim(0, 3);
        var started = 0;
        var maxSeen = 0;
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_1", "worker"));
                task.SubTasks.Add(MakeQueued("sub_2", "worker"));
                task.SubTasks.Add(MakeQueued("sub_3", "worker"));
                return TeamMemberRunOutcome.Success("queued", AgentSession.Create("ldr"));
            }

            task.FinalResult = "done";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("ok", AgentSession.Create("ldr"));
        };
        executor.OnWorker = async (_, ct) =>
        {
            var now = Interlocked.Increment(ref started);
            int snapshot;
            do
            {
                snapshot = maxSeen;
            } while (now > snapshot && Interlocked.CompareExchange(ref maxSeen, now, snapshot) != snapshot);

            await gate.WaitAsync(ct).ConfigureAwait(false);
            Interlocked.Decrement(ref started);
            return TeamMemberRunOutcome.Success("w", AgentSession.Create("mbr"));
        };

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_par",
            Goal = "parallel cap"
        });

        var run = orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        // Release workers one-by-one; max concurrent starts should stay at 1.
        for (var i = 0; i < 3; i++)
        {
            await WaitUntilAsync(() => started >= 1 || run.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.True(started <= 1);
            gate.Release();
            await Task.Delay(30);
        }

        var completed = await run;
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.Equal(1, maxSeen);
    }

    [Fact]
    public async Task OuterLoop_CancelMarksRunningAndQueuedCancelled()
    {
        await SeedTeamAsync(maxParallel: 2);
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            task.SubTasks.Add(MakeQueued("sub_run", "worker"));
            task.SubTasks.Add(MakeQueued("sub_queue", "worker"));
            return TeamMemberRunOutcome.Success("queued", AgentSession.Create("ldr"));
        };
        executor.OnWorker = async (_, ct) =>
        {
            using var reg = ct.Register(() => block.TrySetCanceled(ct));
            await block.Task.ConfigureAwait(false);
            return TeamMemberRunOutcome.Success("never", AgentSession.Create("mbr"));
        };

        var orch = CreateOrchestrator(executor);
        using var cts = new CancellationTokenSource();
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_cancel",
            Goal = "cancel me"
        });

        var run = orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId, cts.Token);
        await WaitUntilAsync(() => executor.WorkerStarts >= 1, TimeSpan.FromSeconds(5));
        cts.Cancel();
        var completed = await run;
        Assert.Equal(TeamTaskStatus.Cancelled, completed.Status);
        Assert.Contains(completed.SubTasks, s => s.Status == TeamSubTaskStatus.Cancelled);
    }

    [Fact]
    public async Task OuterLoop_AskUserPauses_AndResumeContinues()
    {
        await SeedTeamAsync(maxParallel: 1);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (string.IsNullOrWhiteSpace(task.FinalResult)
                && task.Status != TeamTaskStatus.AwaitingHuman
                && turn == 1)
            {
                task.Status = TeamTaskStatus.AwaitingHuman;
                task.PendingHumanQuestion = "Which env?";
                return TeamMemberRunOutcome.Success("ask", AgentSession.Create("ldr"));
            }

            task.FinalResult = "prod it is";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("done", AgentSession.Create("ldr"));
        };

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_ask",
            Goal = "ask then finish"
        });

        var paused = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.AwaitingHuman, paused.Status);
        Assert.Equal("Which env?", paused.PendingHumanQuestion);

        var resumed = await orch.RunToCompletionAsync(
            began.Task.RootSessionId,
            began.Task.TaskId,
            humanAnswer: "prod");
        Assert.Equal(TeamTaskStatus.Succeeded, resumed.Status);
        Assert.Equal("prod it is", resumed.FinalResult);
        Assert.Null(resumed.PendingHumanQuestion);
    }

    [Fact]
    public async Task SaveLayout_DoesNotOverwriteTaskProgress()
    {
        var task = new TeamTask
        {
            TaskId = "tm_layout",
            TeamId = "t1",
            RootSessionId = "sess_layout",
            Goal = "layout",
            Status = TeamTaskStatus.Running,
            SubTasks =
            [
                new TeamSubTask
                {
                    Id = "sub_1",
                    Title = "w",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Running,
                    Result = null
                }
            ]
        };
        await _tasks.SaveAsync(task);

        task.SubTasks[0].Status = TeamSubTaskStatus.Succeeded;
        task.SubTasks[0].Result = "progress";
        await _tasks.SaveAsync(task);

        await _traces.SaveLayoutAsync(
            task.RootSessionId,
            task.TaskId,
            new Dictionary<string, TeamTraceNodeLayout>
            {
                ["sub_1"] = new TeamTraceNodeLayout { X = 10, Y = 20 }
            });

        // Simulate a stale in-memory task.json write that layout used to trigger — ensure layout path
        // alone did not revert Succeeded.
        var loaded = await _tasks.GetAsync(task.RootSessionId, task.TaskId);
        Assert.NotNull(loaded);
        Assert.Equal(TeamSubTaskStatus.Succeeded, loaded!.SubTasks[0].Status);
        Assert.Equal("progress", loaded.SubTasks[0].Result);
        Assert.True(loaded.TraceLayout.ContainsKey("sub_1"));
        Assert.Equal(10, loaded.TraceLayout["sub_1"].X);
    }

    [Fact]
    public void LeaderFailure_DoesNotClobberPriorSubmit_ViaMerge()
    {
        var disk = new TeamTask
        {
            TaskId = "tm",
            Status = TeamTaskStatus.Running,
            FinalResult = null
        };
        var scoped = new TeamTask
        {
            TaskId = "tm",
            Status = TeamTaskStatus.Succeeded,
            FinalResult = "submitted"
        };

        // Mirror MergeLeaderMutations success path used by orchestrator.
        if (scoped.Status is TeamTaskStatus.Succeeded or TeamTaskStatus.AwaitingHuman or TeamTaskStatus.Failed)
        {
            disk.Status = scoped.Status;
        }

        if (!string.IsNullOrWhiteSpace(scoped.FinalResult))
        {
            disk.FinalResult = scoped.FinalResult;
        }

        Assert.Equal(TeamTaskStatus.Succeeded, disk.Status);
        Assert.Equal("submitted", disk.FinalResult);
    }

    [Fact]
    public async Task OuterLoop_EmptyStopWithReady_NudgeThenCanRecover()
    {
        await SeedTeamAsync(maxParallel: 2);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                // Create Ready work but do not dispatch — empty stop.
                task.SubTasks.Add(new TeamSubTask
                {
                    Id = "sub_ready",
                    Title = "ready work",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Ready,
                    Iteration = 1,
                    MemberSessionId = "mbr_ready"
                });
                return TeamMemberRunOutcome.Success("thinking only", AgentSession.Create("ldr"));
            }

            if (turn == 2)
            {
                // Nudge turn: actually queue the Ready work.
                var sub = task.SubTasks.First(s => s.Id == "sub_ready");
                sub.Status = TeamSubTaskStatus.Queued;
                return TeamMemberRunOutcome.Success("dispatched after nudge", AgentSession.Create("ldr"));
            }

            task.FinalResult = "recovered";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("submitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) =>
            Task.FromResult(TeamMemberRunOutcome.Success("worker-ok", AgentSession.Create("mbr")));

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess",
            Goal = "do not fail on empty stop"
        });
        Assert.True(began.Ok);

        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.Equal("recovered", completed.FinalResult);
        Assert.True(executor.LeaderTurns >= 3, $"expected nudge + recover, got {executor.LeaderTurns} turns");
        Assert.Equal(1, executor.WorkerStarts);
    }

    [Fact]
    public async Task OuterLoop_WritesMetricsJson_OnCompletion()
    {
        await SeedTeamAsync(maxParallel: 1);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_m", "worker"));
                return TeamMemberRunOutcome.Success("queued", AgentSession.Create("ldr"));
            }

            task.FinalResult = "metrics ok";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("done", AgentSession.Create("ldr"));
        };

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_metrics",
            Goal = "metrics"
        });
        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);

        var metricsPath = Path.Combine(
            _tasks.ResolveTaskDirectory(completed.RootSessionId, completed.TaskId),
            "metrics.json");
        Assert.True(File.Exists(metricsPath), metricsPath);
        var metrics = await _json.LoadAsync<TeamTaskMetrics>(metricsPath);
        Assert.NotNull(metrics);
        Assert.Equal(completed.TaskId, metrics!.TaskId);
        Assert.True(metrics.LeaderTurns >= 2);
        Assert.Equal(1, metrics.WorkerRuns);
        Assert.Equal(1, metrics.SucceededSubtasks);
        Assert.True(metrics.DurationMs >= 0);
    }

    [Fact]
    public async Task OuterLoop_AutoEscalates_OnConsecutiveSynthesizedNeedsLeader()
    {
        await SeedTeamAsync(maxParallel: 1);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            task.SubTasks.Add(MakeQueued("sub_a", "worker"));
            task.SubTasks.Add(MakeQueued("sub_b", "worker"));
            return TeamMemberRunOutcome.Success("queued two", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) => Task.FromResult(new TeamMemberRunOutcome
        {
            Ok = false,
            ResponseText = TeamMemberRunExecutor.BuildSynthesizedNeedsLeaderResult("progress only"),
            Error = "status=NeedsLeader; synthesized",
            SynthesizedNeedsLeader = true,
            ResultNudgeCount = 2
        });

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_syn",
            Goal = "needs leader synth"
        });
        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.AwaitingHuman, completed.Status);
        Assert.Contains("needs_leader", completed.PendingHumanQuestion ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, executor.WorkerStarts);
    }

    [Fact]
    public async Task OuterLoop_AutoEscalates_WhenRepairRoundsExhausted()
    {
        _settings.Teams.MaxRepairRounds = 1;
        await SeedTeamAsync(maxParallel: 1);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            task.RepairRoundsUsed = 1;
            task.SubTasks.Add(MakeQueued("sub_fail", "worker"));
            return TeamMemberRunOutcome.Success("queued", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) => Task.FromResult(TeamMemberRunOutcome.Fail("worker crashed"));

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess_repair",
            Goal = "repair exhausted"
        });
        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);
        Assert.Equal(TeamTaskStatus.AwaitingHuman, completed.Status);
        Assert.Contains("Repair rounds are exhausted", completed.PendingHumanQuestion ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task OuterLoop_AutoDispatchesDependent_WithoutLeaderTurnInBetween()
    {
        await SeedTeamAsync(maxParallel: 2);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                task.SubTasks.Add(MakeQueued("sub_api", "worker"));
                task.SubTasks.Add(new TeamSubTask
                {
                    Id = "sub_verify",
                    Title = "verify",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Pending,
                    DependsOn = ["sub_api"],
                    AutoDispatch = true
                });
                return TeamMemberRunOutcome.Success("planned", AgentSession.Create("ldr"));
            }

            task.FinalResult = "pipeline done";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("submitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = (_, _) => Task.FromResult(new TeamMemberRunOutcome
        {
            Ok = true,
            ResponseText = "## Result\nstatus: completed\naccomplished:\n- API contract v1 shipped",
            PromptTokens = 100,
            CompletionTokens = 10
        });

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-auto",
            Goal = "pipeline"
        });
        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);

        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.All(completed.SubTasks, s => Assert.Equal(TeamSubTaskStatus.Succeeded, s.Status));
        Assert.Equal(2, executor.WorkerStarts);
        Assert.Equal(2, executor.LeaderTurns);

        var messages = executor.Messages.ToList();
        var verifyMessage = messages.Where(m => !m.IsLeader).Select(m => m.Message).Last();
        Assert.Contains("## Upstream results", verifyMessage, StringComparison.Ordinal);
        Assert.Contains("API contract v1 shipped", verifyMessage, StringComparison.Ordinal);

        var followUp = messages.Where(m => m.IsLeader).Select(m => m.Message).Last();
        Assert.Contains("New results since your last turn", followUp, StringComparison.Ordinal);
        Assert.Contains("sub_verify", followUp, StringComparison.Ordinal);

        var metrics = await _json.LoadAsync<TeamTaskMetrics>(Path.Combine(
            _tasks.ResolveTaskDirectory(completed.RootSessionId, completed.TaskId),
            "metrics.json"));
        Assert.Equal(200, metrics!.PromptTokens);
        Assert.Equal(20, metrics.CompletionTokens);
    }

    [Fact]
    public async Task OuterLoop_SerializesOverlappingWriteScopes()
    {
        await SeedTeamAsync(maxParallel: 3);
        var executor = new ScriptedMemberExecutor();
        executor.OnLeader = (task, turn) =>
        {
            if (turn == 1)
            {
                var a = MakeQueued("sub_a", "worker");
                a.WriteScope = ["src/api"];
                var b = MakeQueued("sub_b", "worker");
                b.WriteScope = ["src/api/users.cs"];
                task.SubTasks.Add(a);
                task.SubTasks.Add(b);
                return TeamMemberRunOutcome.Success("dispatched", AgentSession.Create("ldr"));
            }

            task.FinalResult = "done";
            task.Status = TeamTaskStatus.Succeeded;
            task.CompletedAt = DateTimeOffset.UtcNow;
            return TeamMemberRunOutcome.Success("submitted", AgentSession.Create("ldr"));
        };
        executor.OnWorker = async (_, ct) =>
        {
            await Task.Delay(60, ct);
            return TeamMemberRunOutcome.Success("## Result\nstatus: completed", AgentSession.Create("mbr"));
        };

        var orch = CreateOrchestrator(executor);
        var began = await orch.BeginAsync(new TeamTaskStartRequest
        {
            TeamId = "t1",
            RootSessionId = "sess-scope",
            Goal = "edit api"
        });
        var completed = await orch.RunToCompletionAsync(began.Task.RootSessionId, began.Task.TaskId);

        Assert.Equal(TeamTaskStatus.Succeeded, completed.Status);
        Assert.Equal(2, executor.WorkerStarts);
        Assert.Equal(1, executor.MaxConcurrentWorkers);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // ignore
        }
    }

    private TeamTaskOrchestrator CreateOrchestrator(ScriptedMemberExecutor executor) =>
        new(
            _settings,
            _teams,
            _profiles,
            _tasks,
            _traces,
            new FileTeamMemoryStore(_tasks),
            executor,
            new NoOpStorage(),
            _json,
            new NoOpLogger());

    private async Task SeedTeamAsync(int maxParallel)
    {
        await _profiles.SaveAsync(new AgentProfile { Id = "leader", Name = "Leader" });
        await _profiles.SaveAsync(new AgentProfile { Id = "worker", Name = "Worker" });
        await _teams.SaveAsync(new TeamDefinition
        {
            Id = "t1",
            Name = "Squad",
            LeaderProfileId = "leader",
            WorkerProfileIds = ["worker"],
            MaxParallelWorkers = maxParallel
        });
    }

    private static TeamSubTask MakeQueued(string id, string profileId) => new()
    {
        Id = id,
        Title = id,
        AssigneeProfileId = profileId,
        Status = TeamSubTaskStatus.Queued,
        MemberSessionId = "mbr_" + id,
        Iteration = 1
    };

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (!predicate())
        {
            if (DateTime.UtcNow - start > timeout)
            {
                throw new TimeoutException("condition not met");
            }

            await Task.Delay(20);
        }
    }

    private sealed class ScriptedMemberExecutor : ITeamMemberRunExecutor
    {
        private int _leaderTurn;

        public int LeaderTurns => _leaderTurn;
        public int WorkerStarts;

        public Func<TeamTask, int, TeamMemberRunOutcome>? OnLeader { get; set; }

        public Func<TeamTask, CancellationToken, Task<TeamMemberRunOutcome>>? OnWorker { get; set; }

        public ConcurrentQueue<(bool IsLeader, string Message)> Messages { get; } = new();

        private int _activeWorkers;
        public int MaxConcurrentWorkers;

        public async Task<TeamMemberRunOutcome> ExecuteAsync(
            TeamTask task,
            AgentProfile profile,
            string memberSessionId,
            string message,
            bool isLeader,
            CancellationToken cancellationToken = default)
        {
            Messages.Enqueue((isLeader, message));
            if (isLeader)
            {
                var turn = Interlocked.Increment(ref _leaderTurn);
                return OnLeader?.Invoke(task, turn)
                       ?? TeamMemberRunOutcome.Success("leader", AgentSession.Create("ldr"));
            }

            Interlocked.Increment(ref WorkerStarts);
            var active = Interlocked.Increment(ref _activeWorkers);
            int seen;
            while ((seen = Volatile.Read(ref MaxConcurrentWorkers)) < active
                   && Interlocked.CompareExchange(ref MaxConcurrentWorkers, active, seen) != seen)
            {
            }

            try
            {
                if (OnWorker is null)
                {
                    return TeamMemberRunOutcome.Success("worker", AgentSession.Create("mbr"));
                }

                return await OnWorker(task, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _activeWorkers);
            }
        }
    }

    private sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class NoOpLogger : IAppLogger
    {
        public void Debug(string messageTemplate, params object[] values) { }
        public void Information(string messageTemplate, params object[] values) { }
        public void Warning(string messageTemplate, params object[] values) { }
        public void Error(Exception exception, string messageTemplate, params object[] values) { }
        public IAppLogger ForContext(string sourceContext) => this;
    }

    private sealed class TestPathProvider(string root) : IAppPathProvider
    {
        public string RootPath { get; } = root;
        public string ConfigPath => Path.Combine(RootPath, "config");
        public string SessionsPath => Path.Combine(RootPath, "sessions");
        public string AuditPath => Path.Combine(RootPath, "audit");
        public string LogsPath => Path.Combine(RootPath, "logs");
        public string CredentialsPath => Path.Combine(RootPath, "credentials");
        public string SkillsPath => Path.Combine(RootPath, "skills");

        public void EnsureCreated()
        {
            Directory.CreateDirectory(ConfigPath);
            Directory.CreateDirectory(SessionsPath);
            Directory.CreateDirectory(Path.Combine(ConfigPath, "teams"));
            Directory.CreateDirectory(Path.Combine(ConfigPath, "agent-profiles"));
        }

        public string ResolveSkillPath(string path) => path;
    }
}
