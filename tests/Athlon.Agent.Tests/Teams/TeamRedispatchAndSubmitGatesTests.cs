using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Storage;
using Athlon.Agent.Infrastructure.Teams;

namespace Athlon.Agent.Tests.Teams;

public sealed class TeamRedispatchAndSubmitGatesTests : IDisposable
{
    private readonly string _root;
    private readonly TestPathProvider _paths;
    private readonly FileTeamTaskStore _tasks;
    private readonly FileTeamTraceStore _traces;
    private readonly FileAgentProfileStore _profiles;
    private readonly FileTeamDefinitionStore _teams;
    private readonly AppSettings _settings;

    public TeamRedispatchAndSubmitGatesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "athlon-team-gates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _paths = new TestPathProvider(_root);
        _paths.EnsureCreated();
        var json = new JsonFileStore();
        _tasks = new FileTeamTaskStore(_paths, json);
        _traces = new FileTeamTraceStore(_tasks, json);
        _profiles = new FileAgentProfileStore(_paths, json);
        _teams = new FileTeamDefinitionStore(_paths, json);
        _settings = new AppSettings
        {
            Teams = new TeamsSettings
            {
                Enabled = true,
                MaxRepairRounds = 2
            }
        };
    }

    [Fact]
    public async Task Redispatch_SucceededWithoutConfirmRepair_Denied()
    {
        await SeedAsync(TeamSubTaskStatus.Succeeded);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter(await _tasks.GetAsync("sess", "tm_1") ?? new TeamTask());
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "try again please",
                    ["handoff"] = "do it better",
                    ["acceptance_criteria"] = "same as before"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("confirm_repair", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Redispatch_SucceededWithConfirmRepair_Allowed()
    {
        await SeedAsync(TeamSubTaskStatus.Succeeded);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "verification failed",
                    ["handoff"] = "fix findings",
                    ["acceptance_criteria"] = "tests pass",
                    ["confirm_repair"] = "true"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
    }

    [Fact]
    public async Task Redispatch_VerifyFailReason_Allowed()
    {
        await SeedAsync(TeamSubTaskStatus.Failed);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "verification failed: missing tests",
                    ["handoff"] = "findings:\n- add unit tests",
                    ["acceptance_criteria"] = "unit tests added and green"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(TeamSubTaskStatus.Queued, task!.SubTasks[0].Status);
        Assert.Equal(2, task.SubTasks[0].Iteration);
        Assert.Equal(1, task.RepairRoundsUsed);
        Assert.Equal("unit tests added and green", task.SubTasks[0].AcceptanceCriteria);
    }

    [Fact]
    public async Task Redispatch_WithoutAllowRedispatch_StillAllowed()
    {
        // Profile no longer gates redispatch; only status + handoff + MaxRepairRounds matter.
        await SeedAsync(TeamSubTaskStatus.Failed);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "verification failed",
                    ["handoff"] = "fix the findings",
                    ["acceptance_criteria"] = "findings addressed"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
    }

    [Fact]
    public async Task Redispatch_WhenMaxRepairRoundsReached_Denied()
    {
        await SeedAsync(TeamSubTaskStatus.Failed, repairRoundsUsed: 2);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "verification failed again",
                    ["handoff"] = "more findings",
                    ["acceptance_criteria"] = "still needs green build"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("MaxRepairRounds", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateSubtask_UnknownDependsOn_Denied()
    {
        await SeedTeamForCreateAsync();
        var tool = new TeamCreateSubtaskTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_create_subtask",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["assignee_profile_id"] = "worker",
                    ["title"] = "qa check",
                    ["acceptance_criteria"] = "qa notes written",
                    ["handoff"] = "write qa notes",
                    ["depends_on"] = "sub-placeholder"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("depends_on", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sub-placeholder", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateSubtask_MissingAcceptanceCriteria_Denied()
    {
        await SeedTeamForCreateAsync();
        var tool = new TeamCreateSubtaskTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_create_subtask",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["assignee_profile_id"] = "worker",
                    ["title"] = "qa check",
                    ["handoff"] = "do qa"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("acceptance_criteria", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateSubtask_KnownDependsOn_Allowed()
    {
        await SeedTeamForCreateAsync(withExistingSub: true);
        var tool = new TeamCreateSubtaskTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_create_subtask",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["assignee_profile_id"] = "worker",
                    ["title"] = "qa check",
                    ["acceptance_criteria"] = "qa notes written",
                    ["handoff"] = "write qa notes",
                    ["facts"] = "repo builds",
                    ["constraints"] = "no new deps",
                    ["artifacts"] = "docs/qa.md",
                    ["depends_on"] = "sub_a"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        var created = Assert.Single(task!.SubTasks, s => s.Title == "qa check");
        // sub_a already succeeded, so the auto-dispatch dependent is queued right away.
        Assert.Equal(TeamSubTaskStatus.Queued, created.Status);
        Assert.Equal("qa notes written", created.AcceptanceCriteria);
        Assert.Equal("repo builds", created.Facts);
        Assert.Equal("no new deps", created.Constraints);
        Assert.Contains("docs/qa.md", created.ArtifactRefs);
    }

    [Fact]
    public async Task CreateSubtask_AutoDispatchFalse_StaysReadyForLeaderDispatch()
    {
        await SeedTeamForCreateAsync(withExistingSub: true);
        var tool = new TeamCreateSubtaskTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_create_subtask",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["assignee_profile_id"] = "worker",
                    ["title"] = "manual",
                    ["acceptance_criteria"] = "done",
                    ["handoff"] = "do it",
                    ["depends_on"] = "sub_a",
                    ["auto_dispatch"] = "false"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        var created = Assert.Single(task!.SubTasks, s => s.Title == "manual");
        Assert.Equal(TeamSubTaskStatus.Ready, created.Status);
    }

    [Fact]
    public async Task Submit_Completed_WithoutVerifyPass_DeniedForCodeGoal()
    {
        await SeedAsync(TeamSubTaskStatus.Succeeded);
        var task = (await _tasks.GetAsync("sess", "tm_1"))!;
        task.Goal = "implement the fix and add unit tests";
        task.SubTasks[0].Result = """
            ## Result
            status: completed
            accomplished:
            - changed code
            """;
        await _tasks.SaveAsync(task);
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "shipped",
                    ["disposition"] = "completed"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("Verify required", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Submit_Completed_WithVerifyPass_Allowed()
    {
        await SeedAsync(TeamSubTaskStatus.Succeeded);
        var task = (await _tasks.GetAsync("sess", "tm_1"))!;
        task.Goal = "implement the fix";
        task.SubTasks[0].Result = """
            ## Result
            status: completed
            verdict: pass
            findings:
            - green
            """;
        await _tasks.SaveAsync(task);
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "shipped",
                    ["disposition"] = "completed"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
    }

    [Fact]
    public async Task CancelSubtask_Queued_Allowed()
    {
        await SeedAsync(TeamSubTaskStatus.Queued);
        var tool = new TeamCancelSubtaskTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_cancel_subtask",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "obsolete after failure"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(TeamSubTaskStatus.Cancelled, task!.SubTasks[0].Status);
    }

    [Fact]
    public async Task Redispatch_MissingAcceptanceCriteria_Denied()
    {
        await SeedAsync(TeamSubTaskStatus.Failed);
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "try again",
                    ["handoff"] = "more context"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("acceptance_criteria", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Submit_WithRunningSubtask_Denied()
    {
        await SeedAsync(TeamSubTaskStatus.Running);
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "all done",
                    ["disposition"] = "completed"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("Work remaining", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Submit_WithFailedAndCompletedDisposition_Denied()
    {
        await SeedAsync(TeamSubTaskStatus.Failed);
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "here is the release notes",
                    ["disposition"] = "completed"
                })),
            default);
        Assert.False(result.Succeeded);
        var text = $"{result.Summary}\n{result.Error}\n{result.Content}";
        Assert.Contains("Unresolved failures", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Submit_WithFailedAndPartialDisposition_Allowed()
    {
        await SeedAsync(TeamSubTaskStatus.Failed);
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "partial deliverable",
                    ["disposition"] = "partial"
                })),
            default);
        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(TeamTaskStatus.Succeeded, task!.Status);
        Assert.Equal("partial deliverable", task.FinalResult);
    }

    [Fact]
    public async Task CancelSubtask_PendingAndReady_Allowed()
    {
        await SeedSubtasksAsync(
            new TeamSubTask { Id = "sub_a", Title = "a", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Ready },
            new TeamSubTask
            {
                Id = "sub_b", Title = "b", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Pending,
                DependsOn = ["sub_a"]
            });
        var tool = new TeamCancelSubtaskTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        foreach (var id in new[] { "sub_b", "sub_a" })
        {
            var result = await tool.InvokeAsync(
                new ToolInvocation(
                    "team_cancel_subtask",
                    ToolCallArguments.FromStrings(new Dictionary<string, string> { ["subtask_id"] = id })),
                default);
            Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        }

        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.All(task!.SubTasks, s => Assert.Equal(TeamSubTaskStatus.Cancelled, s.Status));
    }

    [Fact]
    public async Task Submit_Partial_AutoCancelsPendingBlockedByFailure()
    {
        await SeedSubtasksAsync(
            new TeamSubTask { Id = "sub_a", Title = "a", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Failed },
            new TeamSubTask
            {
                Id = "sub_b", Title = "b", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Pending,
                DependsOn = ["sub_a"]
            });
        var tool = new TeamSubmitResultTool(_settings, _tasks, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_submit_result",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["result"] = "partial",
                    ["disposition"] = "partial"
                })),
            default);

        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(TeamSubTaskStatus.Cancelled, task!.SubTasks[1].Status);
        Assert.Equal(TeamTaskStatus.Succeeded, task.Status);
    }

    [Fact]
    public async Task Redispatch_ContinuesPreviousSessionByDefault_FreshSessionOnRequest()
    {
        await SeedSubtasksAsync(new TeamSubTask
        {
            Id = "sub_a", Title = "a", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Failed,
            MemberSessionId = "mbr_original", Iteration = 1, Result = "prev"
        });
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var args = new Dictionary<string, string>
        {
            ["subtask_id"] = "sub_a",
            ["reason"] = "verify failed",
            ["handoff"] = "fix it",
            ["acceptance_criteria"] = "green"
        };

        var first = await tool.InvokeAsync(new ToolInvocation("team_redispatch", ToolCallArguments.FromStrings(args)), default);
        Assert.True(first.Succeeded, first.Error ?? first.Content ?? first.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal("mbr_original", task!.SubTasks[0].MemberSessionId);
        Assert.True(task.SubTasks[0].ContinueSession);

        task.SubTasks[0].Status = TeamSubTaskStatus.Failed;
        await _tasks.SaveAsync(task);
        args["fresh_session"] = "true";
        var second = await tool.InvokeAsync(new ToolInvocation("team_redispatch", ToolCallArguments.FromStrings(args)), default);
        Assert.True(second.Succeeded, second.Error ?? second.Content ?? second.Summary);
        task = await _tasks.GetAsync("sess", "tm_1");
        Assert.NotEqual("mbr_original", task!.SubTasks[0].MemberSessionId);
        Assert.False(task.SubTasks[0].ContinueSession);
    }

    [Fact]
    public async Task Redispatch_RevivesLegacyCascadeCancelledDependents()
    {
        await SeedSubtasksAsync(
            new TeamSubTask { Id = "sub_a", Title = "a", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Failed },
            new TeamSubTask
            {
                Id = "sub_b", Title = "b", AssigneeProfileId = "worker", Status = TeamSubTaskStatus.Cancelled,
                DependsOn = ["sub_a"], Error = TeamWorkerHelpers.LegacyCascadeCancelError
            });
        var tool = new TeamRedispatchTool(_settings, _tasks, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_redispatch",
                ToolCallArguments.FromStrings(new Dictionary<string, string>
                {
                    ["subtask_id"] = "sub_a",
                    ["reason"] = "retry",
                    ["handoff"] = "fix",
                    ["acceptance_criteria"] = "ok"
                })),
            default);

        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(TeamSubTaskStatus.Pending, task!.SubTasks[1].Status);
        Assert.Null(task.SubTasks[1].Error);
    }

    [Fact]
    public async Task Plan_CreatesLinkedDag_QueuesRoots_AndAutoDispatchesDependents()
    {
        await SeedTeamForCreateAsync();
        var tool = new TeamPlanTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);
        var result = await tool.InvokeAsync(
            new ToolInvocation(
                "team_plan",
                ToolCallArguments.Parse("""
                    {
                      "subtasks": [
                        { "key": "api", "assignee_profile_id": "worker", "title": "API", "handoff": "build api",
                          "acceptance_criteria": "endpoint works", "write_scope": "src/api/**" },
                        { "key": "ui", "assignee_profile_id": "worker", "title": "UI", "handoff": "build ui",
                          "acceptance_criteria": "page renders", "write_scope": "src/ui/**" },
                        { "key": "verify", "assignee_profile_id": "worker", "title": "Verify", "handoff": "run tests",
                          "acceptance_criteria": "verdict pass", "depends_on": "api, ui" }
                      ]
                    }
                    """)),
            default);

        Assert.True(result.Succeeded, result.Error ?? result.Content ?? result.Summary);
        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Equal(3, task!.SubTasks.Count);
        var api = task.SubTasks.Single(s => s.Title == "API");
        var ui = task.SubTasks.Single(s => s.Title == "UI");
        var verify = task.SubTasks.Single(s => s.Title == "Verify");
        Assert.Equal(TeamSubTaskStatus.Queued, api.Status);
        Assert.Equal(TeamSubTaskStatus.Queued, ui.Status);
        Assert.Equal(["src/api/**"], api.WriteScope);
        Assert.Equal(TeamSubTaskStatus.Pending, verify.Status);
        Assert.True(verify.AutoDispatch);
        Assert.Equal(new[] { api.Id, ui.Id }.Order(), verify.DependsOn.Order());
    }

    [Fact]
    public async Task Plan_RejectsCyclesAndUnknownKeys_WithoutWriting()
    {
        await SeedTeamForCreateAsync();
        var tool = new TeamPlanTool(_settings, _tasks, _teams, _profiles, _traces);
        using var scope = TeamTaskExecutionScope.Enter((await _tasks.GetAsync("sess", "tm_1"))!);

        var cycle = await tool.InvokeAsync(
            new ToolInvocation(
                "team_plan",
                ToolCallArguments.Parse("""
                    { "subtasks": [
                      { "key": "a", "assignee_profile_id": "worker", "title": "A", "handoff": "h", "acceptance_criteria": "c", "depends_on": "b" },
                      { "key": "b", "assignee_profile_id": "worker", "title": "B", "handoff": "h", "acceptance_criteria": "c", "depends_on": "a" }
                    ] }
                    """)),
            default);
        Assert.False(cycle.Succeeded);
        Assert.Contains("cycle", $"{cycle.Summary}\n{cycle.Error}\n{cycle.Content}", StringComparison.OrdinalIgnoreCase);

        var unknown = await tool.InvokeAsync(
            new ToolInvocation(
                "team_plan",
                ToolCallArguments.Parse("""
                    { "subtasks": [
                      { "key": "a", "assignee_profile_id": "worker", "title": "A", "handoff": "h", "acceptance_criteria": "c", "depends_on": "nope" }
                    ] }
                    """)),
            default);
        Assert.False(unknown.Succeeded);

        var task = await _tasks.GetAsync("sess", "tm_1");
        Assert.Empty(task!.SubTasks);
    }

    [Fact]
    public async Task MemoryStore_VersionConflict_AndPinnedEntriesSurviveEviction()
    {
        var store = new FileTeamMemoryStore(_tasks);
        var first = await store.PutAsync("sess", "tm_mem", new TeamMemoryEntry { Key = "contract", Content = "v1", Pinned = true }, null);
        Assert.Equal(1, first.Current!.Version);

        var stale = await store.PutAsync("sess", "tm_mem", new TeamMemoryEntry { Key = "contract", Content = "v2" }, expectedVersion: 0);
        Assert.Equal(TeamMemoryPutStatus.VersionConflict, stale.Status);
        Assert.Equal("v1", (await store.GetAsync("sess", "tm_mem", "contract"))!.Content);

        var ok = await store.PutAsync("sess", "tm_mem", new TeamMemoryEntry { Key = "contract", Content = "v2", Pinned = true }, expectedVersion: 1);
        Assert.Equal(TeamMemoryPutStatus.Stored, ok.Status);
        Assert.Equal(2, ok.Current!.Version);

        for (var i = 0; i < ITeamMemoryStore.MaxEntries + 5; i++)
        {
            await store.PutAsync("sess", "tm_mem", new TeamMemoryEntry { Key = $"auto:{i}", Content = "x", Tags = ["auto"] });
        }

        var all = await store.ListAsync("sess", "tm_mem", limit: 0);
        Assert.Equal(ITeamMemoryStore.MaxEntries, all.Count);
        Assert.Contains(all, e => e.Key == "contract" && e.Content == "v2");
    }

    private async Task SeedSubtasksAsync(params TeamSubTask[] subtasks)
    {
        await _profiles.SaveAsync(new AgentProfile { Id = "worker", Name = "Worker" });
        await _tasks.SaveAsync(new TeamTask
        {
            TaskId = "tm_1",
            TeamId = "t1",
            RootSessionId = "sess",
            Goal = "g",
            Status = TeamTaskStatus.Running,
            SubTasks = subtasks.ToList()
        });
    }

    private async Task SeedAsync(TeamSubTaskStatus status, int repairRoundsUsed = 0)
    {
        await _profiles.SaveAsync(new AgentProfile
        {
            Id = "worker",
            Name = "Worker"
        });
        await _tasks.SaveAsync(new TeamTask
        {
            TaskId = "tm_1",
            TeamId = "t1",
            RootSessionId = "sess",
            Goal = "g",
            Status = TeamTaskStatus.Running,
            RepairRoundsUsed = repairRoundsUsed,
            SubTasks =
            [
                new TeamSubTask
                {
                    Id = "sub_a",
                    Title = "work",
                    AssigneeProfileId = "worker",
                    Status = status,
                    Iteration = 1,
                    Result = "prev"
                }
            ]
        });
    }

    private async Task SeedTeamForCreateAsync(bool withExistingSub = false)
    {
        await _profiles.SaveAsync(new AgentProfile { Id = "leader", Name = "Leader" });
        await _profiles.SaveAsync(new AgentProfile { Id = "worker", Name = "Worker" });
        await _teams.SaveAsync(new TeamDefinition
        {
            Id = "t1",
            Name = "Squad",
            LeaderProfileId = "leader",
            WorkerProfileIds = ["worker"]
        });
        await _tasks.SaveAsync(new TeamTask
        {
            TaskId = "tm_1",
            TeamId = "t1",
            RootSessionId = "sess",
            Goal = "g",
            Status = TeamTaskStatus.Running,
            SubTasks = withExistingSub
                ?
                [
                    new TeamSubTask
                    {
                        Id = "sub_a",
                        Title = "impl",
                        AssigneeProfileId = "worker",
                        Status = TeamSubTaskStatus.Succeeded,
                        Iteration = 1
                    }
                ]
                : []
        });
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
