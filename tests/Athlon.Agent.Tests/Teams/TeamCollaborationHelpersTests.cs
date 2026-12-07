using Athlon.Agent.Core.Teams;
using Athlon.Agent.Infrastructure.Teams;

namespace Athlon.Agent.Tests.Teams;

public sealed class TeamCollaborationHelpersTests
{
    [Fact]
    public void RefreshReady_AutoDispatch_QueuesDependentWhenDependenciesSucceed()
    {
        var task = new TeamTask
        {
            SubTasks =
            [
                new TeamSubTask { Id = "a", Status = TeamSubTaskStatus.Succeeded },
                new TeamSubTask { Id = "b", Status = TeamSubTaskStatus.Pending, DependsOn = ["a"], AutoDispatch = true },
                new TeamSubTask { Id = "c", Status = TeamSubTaskStatus.Pending, DependsOn = ["a"] }
            ]
        };

        var queued = TeamWorkerHelpers.RefreshReady(task);

        Assert.Equal(["b"], queued.Select(s => s.Id));
        Assert.Equal(TeamSubTaskStatus.Queued, task.SubTasks[1].Status);
        Assert.False(string.IsNullOrWhiteSpace(task.SubTasks[1].MemberSessionId));
        Assert.Equal(TeamSubTaskStatus.Ready, task.SubTasks[2].Status);
    }

    [Fact]
    public void RefreshReady_AutoDispatch_DoesNotStartRootSubtasks()
    {
        var task = new TeamTask
        {
            SubTasks = [new TeamSubTask { Id = "a", Status = TeamSubTaskStatus.Pending, AutoDispatch = true }]
        };

        TeamWorkerHelpers.RefreshReady(task);

        Assert.Equal(TeamSubTaskStatus.Ready, task.SubTasks[0].Status);
    }

    [Fact]
    public void CancelUnreachablePending_OnlyWhenNothingCanRun()
    {
        var task = new TeamTask
        {
            SubTasks =
            [
                new TeamSubTask { Id = "a", Status = TeamSubTaskStatus.Failed },
                new TeamSubTask { Id = "b", Status = TeamSubTaskStatus.Pending, DependsOn = ["a"] },
                new TeamSubTask { Id = "c", Status = TeamSubTaskStatus.Running }
            ]
        };

        Assert.Empty(TeamWorkerHelpers.CancelUnreachablePending(task, "x"));

        task.SubTasks[2].Status = TeamSubTaskStatus.Succeeded;
        var cancelled = TeamWorkerHelpers.CancelUnreachablePending(task, "x");

        Assert.Equal(["b"], cancelled.Select(s => s.Id));
        Assert.Equal(TeamSubTaskStatus.Cancelled, task.SubTasks[1].Status);
    }

    [Fact]
    public void ReviveCascadeCancelledDependents_ReopensLegacyCascadeChain()
    {
        var task = new TeamTask
        {
            SubTasks =
            [
                new TeamSubTask { Id = "a", Status = TeamSubTaskStatus.Queued },
                new TeamSubTask
                {
                    Id = "b", DependsOn = ["a"], Status = TeamSubTaskStatus.Cancelled,
                    Error = TeamWorkerHelpers.LegacyCascadeCancelError
                },
                new TeamSubTask
                {
                    Id = "c", DependsOn = ["b"], Status = TeamSubTaskStatus.Cancelled,
                    Error = TeamWorkerHelpers.LegacyCascadeCancelError
                },
                new TeamSubTask
                {
                    Id = "d", DependsOn = ["a"], Status = TeamSubTaskStatus.Cancelled, Error = "cancelled by leader"
                }
            ]
        };

        var revived = TeamWorkerHelpers.ReviveCascadeCancelledDependents(task, "a");

        Assert.Equal(["b", "c"], revived.Select(s => s.Id).Order());
        Assert.Equal(TeamSubTaskStatus.Cancelled, task.SubTasks[3].Status);
    }

    [Theory]
    [InlineData("src/api", "src/api/user.cs", true)]
    [InlineData("src/api/**", "src/api/user.cs", true)]
    [InlineData("./src/ui/", "src/ui/app.tsx", true)]
    [InlineData("src/api/**", "src/ui/**", false)]
    [InlineData("src/api.cs", "src/api2.cs", false)]
    [InlineData("*.md", "docs/a.md", true)]
    public void ScopesOverlap_IsConservativePrefixMatch(string a, string b, bool expected) =>
        Assert.Equal(expected, TeamWorkerHelpers.ScopesOverlap(a, b));

    [Fact]
    public void FindWriteScopeConflict_IgnoresUndeclaredScopes()
    {
        var candidate = new TeamSubTask { Id = "x", WriteScope = ["src/api"] };
        var undeclared = new TeamSubTask { Id = "y" };
        var overlapping = new TeamSubTask { Id = "z", WriteScope = ["src/api/user.cs"] };

        Assert.Null(TeamWorkerHelpers.FindWriteScopeConflict(candidate, [undeclared]));
        Assert.Same(overlapping, TeamWorkerHelpers.FindWriteScopeConflict(candidate, [undeclared, overlapping]));
        Assert.Null(TeamWorkerHelpers.FindWriteScopeConflict(new TeamSubTask { Id = "w" }, [overlapping]));
    }

    [Fact]
    public void BuildWorkerMessage_InjectsUpstreamResultsAndArtifacts()
    {
        var api = new TeamSubTask
        {
            Id = "sub_api",
            Title = "API",
            Status = TeamSubTaskStatus.Succeeded,
            Result = "## Result\nstatus: completed\naccomplished:\n- POST /users added",
            ArtifactRefs = ["src/api/users.cs"]
        };
        var ui = new TeamSubTask
        {
            Id = "sub_ui",
            Title = "UI",
            DependsOn = ["sub_api"],
            WriteScope = ["src/ui"]
        };
        var task = new TeamTask { Goal = "users feature", SubTasks = [api, ui] };

        var message = TeamWorkerHelpers.BuildWorkerMessage(task, ui);

        Assert.Contains("## Upstream results", message, StringComparison.Ordinal);
        Assert.Contains("POST /users added", message, StringComparison.Ordinal);
        Assert.Contains("artifacts: src/api/users.cs", message, StringComparison.Ordinal);
        Assert.Contains("Your declared write scope: src/ui", message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildWorkerMessage_ContinueSession_SkipsRepeatedFindings()
    {
        var sub = new TeamSubTask
        {
            Id = "sub_a",
            Title = "impl",
            Iteration = 2,
            ContinueSession = true,
            PrevFindings = "OLD FINDINGS",
            PrevResultSummary = "OLD SUMMARY",
            RedispatchReason = "verify failed"
        };
        var message = TeamWorkerHelpers.BuildWorkerMessage(new TeamTask { Goal = "g", SubTasks = [sub] }, sub);

        Assert.Contains("continuing your previous attempt", message, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD FINDINGS", message, StringComparison.Ordinal);

        sub.ContinueSession = false;
        var fresh = TeamWorkerHelpers.BuildWorkerMessage(new TeamTask { Goal = "g", SubTasks = [sub] }, sub);
        Assert.Contains("OLD FINDINGS", fresh, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("修复登录页面的bug", true)]
    [InlineData("实现用户注册接口", true)]
    [InlineData("Fix the flaky login test", true)]
    [InlineData("build a quarterly sales report", false)]
    [InlineData("总结一下这篇文章", false)]
    [InlineData("prefix analysis of debugging culture", false)]
    public void VerifyGate_DetectsCodeGoalsInChineseAndEnglish(string goal, bool expected) =>
        Assert.Equal(expected, TeamVerifyGates.LooksLikeCodeGoal(new TeamTask { Goal = goal }));

    [Fact]
    public void FileLeases_BlockSecondSubtask_UntilReleased()
    {
        const string root = "sess-lease";
        var taskId = "tm_" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(TeamFileLeaseRegistry.TryAcquire(root, taskId, "sub_a", ["/w/src/a.cs"]));
            Assert.Null(TeamFileLeaseRegistry.TryAcquire(root, taskId, "sub_a", ["/w/src/a.cs"]));

            var conflict = TeamFileLeaseRegistry.TryAcquire(root, taskId, "sub_b", ["/w/src/b.cs", "/w/src/a.cs"]);
            Assert.Equal(("/w/src/a.cs", "sub_a"), conflict);
            // Nothing is partially acquired on conflict.
            Assert.Null(TeamFileLeaseRegistry.TryAcquire(root, taskId, "sub_c", ["/w/src/b.cs"]));

            TeamFileLeaseRegistry.ReleaseAll(root, taskId, "sub_a");
            Assert.Null(TeamFileLeaseRegistry.TryAcquire(root, taskId, "sub_b", ["/w/src/a.cs"]));
        }
        finally
        {
            TeamFileLeaseRegistry.ReleaseTask(root, taskId);
        }
    }

    [Fact]
    public void ExtractWriteTargets_ParsesV4AAndUnifiedPatches()
    {
        const string v4a = """
            *** Begin Patch
            *** Update File: src/a.cs
            @@
            -old
            +++ not a header
            *** Add File: src/b.cs
            +new
            *** End Patch
            """;
        Assert.Equal(["src/a.cs", "src/b.cs"], TeamFileLeaseRegistry.ExtractWriteTargets("apply_patch", null, v4a));

        const string unified = """
            --- a/src/c.cs
            +++ b/src/c.cs
            @@ -1 +1 @@
            -x
            +y
            """;
        Assert.Equal(["src/c.cs"], TeamFileLeaseRegistry.ExtractWriteTargets("apply_patch", null, unified));
        Assert.Equal(["x.txt"], TeamFileLeaseRegistry.ExtractWriteTargets("file_write", "x.txt", null));
        Assert.Empty(TeamFileLeaseRegistry.ExtractWriteTargets("file_read", "x.txt", null));
    }
}
