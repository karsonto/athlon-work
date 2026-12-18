using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Storage;
using Athlon.Agent.Infrastructure.Teams;

namespace Athlon.Agent.Tests.Teams;

public sealed class TeamChatArtifactsTests : IDisposable
{
    private readonly string _root;
    private readonly TestPathProvider _paths;
    private readonly JsonFileStore _json;
    private readonly FileTeamTaskStore _tasks;

    public TeamChatArtifactsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "athlon-team-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _paths = new TestPathProvider(_root);
        _paths.EnsureCreated();
        _json = new JsonFileStore();
        _tasks = new FileTeamTaskStore(_paths, _json);
        TeamChatArtifacts.ConfigureTaskStore(_tasks);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ParsesQueryAndPathForms()
    {
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "done [open](athlon://team-trace?taskId=tm_abc123)",
            out var a));
        Assert.Equal("tm_abc123", a);

        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "see athlon://team-trace/tm_xyz",
            out var b));
        Assert.Equal("tm_xyz", b);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ParsesTaskIdAmongOtherQueryParams()
    {
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace?foo=bar&taskId=tm_xyz&baz=1",
            out var id));

        Assert.Equal("tm_xyz", id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_IsCaseInsensitiveOnPrefixButPreservesIdCase()
    {
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "ATHLON://TEAM-TRACE?taskId=Tm_UP",
            out var id));

        Assert.Equal("Tm_UP", id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_StopsPathFormAtWhitespace()
    {
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "see athlon://team-trace/tm_a trailing words",
            out var id));

        Assert.Equal("tm_a", id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_StopsPathFormAtQueryStart()
    {
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace/tm_abc?x=1",
            out var id));

        Assert.Equal("tm_abc", id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ReturnsFirstIdWhenContentMentionsSeveral()
    {
        // Characterization: one message yields at most one id (the first match) — the
        // multi-task sweep lives in the caller's message loop, not here.
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace?taskId=tm_one then athlon://team-trace?taskId=tm_two",
            out var id));

        Assert.Equal("tm_one", id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ReturnsFalseForContentWithoutTraceLink()
    {
        Assert.False(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "just regular prose, no links at all",
            out var id));

        Assert.Equal(string.Empty, id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ReturnsFalseForBlankInput()
    {
        Assert.False(TeamChatArtifacts.TryParseTeamTaskIdFromContent(null, out var a));
        Assert.Equal(string.Empty, a);

        Assert.False(TeamChatArtifacts.TryParseTeamTaskIdFromContent("   ", out var b));
        Assert.Equal(string.Empty, b);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ReturnsFalseForBarePrefix()
    {
        Assert.False(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace",
            out var id));

        Assert.Equal(string.Empty, id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_ReturnsFalseForEmptyTaskIdValue()
    {
        Assert.False(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace?taskId=",
            out var id));

        Assert.Equal(string.Empty, id);
    }

    [Fact]
    public void TryParseTeamTaskIdFromContent_QueryWithoutEqualsFallsBackToPathParse()
    {
        // Characterization of current behavior (a quirk worth knowing, not endorsing): when the
        // query segment has no '=', the loop skips it and the fallback path parse hands back the
        // literal token. Locked so the F4 extraction cannot silently change it.
        Assert.True(TeamChatArtifacts.TryParseTeamTaskIdFromContent(
            "athlon://team-trace?taskId",
            out var id));

        Assert.Equal("taskId", id);
    }

    [Fact]
    public void FormatStepMarkdown_IncludesBody()
    {
        var md = TeamChatArtifacts.FormatStepMarkdown(new TeamRunProgress
        {
            Kind = TeamRunProgressKind.WorkerCompleted,
            RootSessionId = "s",
            TaskId = "t",
            Title = "Recipe Runner",
            StatusLabel = "Succeeded",
            Iteration = 2,
            ResponseText = "## Result\nstatus: completed\nfull body here"
        });

        Assert.Contains("### Teams · Recipe Runner · Succeeded · iter 2", md, StringComparison.Ordinal);
        Assert.Contains("full body here", md, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatStepMarkdown_TaskStarted_IncludesTraceDeepLink()
    {
        var md = TeamChatArtifacts.FormatStepMarkdown(new TeamRunProgress
        {
            Kind = TeamRunProgressKind.TaskStarted,
            RootSessionId = "s",
            TaskId = "tm_abc123",
            Title = "Architecture Optimizer",
            StatusLabel = "Running",
            ResponseText = "optimize the layering"
        });

        Assert.Contains("<!-- athlon-team-trace:tm_abc123 -->", md, StringComparison.Ordinal);
        Assert.Contains("### Teams · Architecture Optimizer", md, StringComparison.Ordinal);
        Assert.Contains("**Running**", md, StringComparison.Ordinal);
        Assert.Contains("athlon://team-trace?taskId=tm_abc123", md, StringComparison.Ordinal);
        Assert.Contains("optimize the layering", md, StringComparison.Ordinal);
        Assert.Contains("放大 Trace", md, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatTracePreviewMarkdown_IncludesRecentLines()
    {
        var state = new TeamTracePreviewState
        {
            TaskId = "tm_1",
            Title = "Demo",
            StatusLabel = "Running",
            GoalPreview = "ship it"
        };
        state.RememberLine("Leader · Running");
        state.RememberLine("Worker A · Succeeded · iter 1");

        var md = TeamChatArtifacts.FormatTracePreviewMarkdown(state);

        Assert.Contains("- Leader · Running", md, StringComparison.Ordinal);
        Assert.Contains("- Worker A · Succeeded · iter 1", md, StringComparison.Ordinal);
        Assert.Contains("2 updates", md, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatStepMarkdown_TruncatesLongBody()
    {
        var md = TeamChatArtifacts.FormatStepMarkdown(new TeamRunProgress
        {
            Kind = TeamRunProgressKind.LeaderTurnCompleted,
            RootSessionId = "s",
            TaskId = "t",
            Title = "Leader",
            StatusLabel = "Running",
            ResponseText = new string('x', 800)
        });

        Assert.Contains("Teams Trace", md, StringComparison.Ordinal);
        Assert.True(md.Length < 800);
    }

    [Fact]
    public async Task CollectTaskFiles_IncludesApplyPatchPathsFromUpdateMarkers()
    {
        var task = new TeamTask
        {
            RootSessionId = "sess-patch",
            TaskId = "tm_patch1",
            TeamId = "t1",
            Goal = "patch",
            Status = TeamTaskStatus.Succeeded,
            SubTasks =
            [
                new TeamSubTask
                {
                    Id = "sub_1",
                    Title = "Runner",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Succeeded,
                    MemberSessionId = "mbr_patch",
                    Iteration = 1
                }
            ]
        };
        await _tasks.SaveAsync(task);

        var memberDir = _tasks.ResolveMemberDirectory(task.RootSessionId, task.TaskId, "mbr_patch");
        Directory.CreateDirectory(memberDir);
        var patch = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-p",
                "Tool `apply_patch` succeeded.",
                "",
                "Arguments: patch=*** Begin Patch",
                "*** Update File: src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs",
                "@@",
                "+    private void OnChatPagePropertyChanged()",
                "*** End Patch",
                "Summary: Patched 1 file(s)",
                "",
                "src/Athlon.Agent.App/ViewModels/MainShellViewModel.cs"));
        var session = AgentSession.Create("mbr_patch").WithMessages([patch]);
        await _json.SaveAsync(Path.Combine(memberDir, "session.json"), session);

        var files = TeamChatArtifacts.CollectTaskFiles(task, _tasks);
        Assert.Contains(
            files,
            f => f.RelativePath.Replace('\\', '/')
                .Contains("MainShellViewModel.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CollectTaskFiles_MergesMemberFileEdits()
    {
        var task = new TeamTask
        {
            RootSessionId = "sess1",
            TaskId = "tm_files1",
            TeamId = "t1",
            Goal = "edit",
            Status = TeamTaskStatus.Succeeded,
            LeaderSessionId = "ldr_1",
            SubTasks =
            [
                new TeamSubTask
                {
                    Id = "sub_1",
                    Title = "Runner",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Succeeded,
                    MemberSessionId = "mbr_1",
                    Iteration = 1
                }
            ]
        };
        await _tasks.SaveAsync(task);

        var memberDir = _tasks.ResolveMemberDirectory(task.RootSessionId, task.TaskId, "mbr_1");
        Directory.CreateDirectory(memberDir);
        var edit = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = src/Foo.cs",
                "Summary: Edited",
                "",
                "--- a/src/Foo.cs",
                "+++ b/src/Foo.cs",
                "@@ -1,1 +1,1 @@",
                "-old",
                "+new"));
        var session = AgentSession.Create("mbr_1").WithMessages([edit]);
        await _json.SaveAsync(Path.Combine(memberDir, "session.json"), session);

        var files = TeamChatArtifacts.CollectTaskFiles(task, _tasks);
        Assert.Contains(files, f => f.RelativePath.Replace('\\', '/').Contains("src/Foo.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildReplayEvents_RebuildsFilesChanged_FromTeamTraceLink()
    {
        var task = new TeamTask
        {
            RootSessionId = "sess-replay",
            TaskId = "tm_replay1",
            TeamId = "t1",
            Goal = "edit",
            Status = TeamTaskStatus.Succeeded,
            SubTasks =
            [
                new TeamSubTask
                {
                    Id = "sub_1",
                    Title = "Runner",
                    AssigneeProfileId = "worker",
                    Status = TeamSubTaskStatus.Succeeded,
                    MemberSessionId = "mbr_replay",
                    Iteration = 1
                }
            ]
        };
        await _tasks.SaveAsync(task);

        var memberDir = _tasks.ResolveMemberDirectory(task.RootSessionId, task.TaskId, "mbr_replay");
        Directory.CreateDirectory(memberDir);
        var edit = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-r",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = Bar.cs",
                "Summary: Edited",
                "",
                "--- a/Bar.cs",
                "+++ b/Bar.cs",
                "@@ -1,1 +1,1 @@",
                "-a",
                "+b"));
        var session = AgentSession.Create("mbr_replay").WithMessages([edit]);
        await _json.SaveAsync(Path.Combine(memberDir, "session.json"), session);

        var user = ChatMessage.Create(MessageRole.User, "optimize");
        var assistant = ChatMessage.Create(
            MessageRole.Assistant,
            "Done. [Trace](athlon://team-trace?taskId=tm_replay1)");

        var events = ChatEventSerializer.BuildReplayEvents(
            [new ChatMessageViewModel(user), new ChatMessageViewModel(assistant)],
            showToolCalls: false,
            rootSessionId: task.RootSessionId);

        Assert.Contains(events, json => json.Contains("FILES_CHANGED", StringComparison.Ordinal));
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
