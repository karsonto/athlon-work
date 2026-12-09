using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Events;
using Athlon.Agent.Core.TrainingData;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Storage.Repositories;

namespace Athlon.Agent.Tests;

public sealed class TrainingDataFlywheelTests
{
    [Fact]
    public void CorrectionDetector_DetectsSameToolRetry()
    {
        var messages = BuildCorrectionMessages(sameTool: true);
        var trajectories = CorrectionDetector.Detect(messages);
        Assert.Single(trajectories);
        Assert.Equal("file_read", trajectories[0].FailedToolCall.Name);
        Assert.Equal("file_read", trajectories[0].SuccessfulToolCall.Name);
    }

    [Fact]
    public void CorrectionDetector_DetectsToolSelection()
    {
        var messages = BuildCorrectionMessages(sameTool: false);
        Assert.Empty(CorrectionDetector.Detect(messages));
        var selections = CorrectionDetector.DetectToolSelection(messages);
        Assert.Single(selections);
        Assert.Equal("file_read", selections[0].FailedToolCall.Name);
        Assert.Equal("grep_files", selections[0].SuccessfulToolCall.Name);
    }

    [Fact]
    public void Extractor_ToolSelectionDpo_HasSource()
    {
        var session = AgentSession.Create("t").WithMessages(BuildCorrectionMessages(sameTool: false));
        var pairs = TurnTrajectoryExtractor.ExtractToolSelectionPreferencePairs(session);
        Assert.Single(pairs);
        Assert.Equal("tool-selection-dpo", pairs[0].Metadata.Source);
        Assert.NotNull(pairs[0].Metadata.ErrorClass);
    }

    [Fact]
    public void Extractor_SuccessfulTurn_RequiresNoErrors()
    {
        var ok = AgentSession.Create("ok").WithMessages(BuildSuccessfulToolTurn());
        var sample = TurnTrajectoryExtractor.ExtractSuccessfulTurnSample(ok);
        Assert.NotNull(sample);
        Assert.Equal("agent-success-turn", sample!.Metadata.Source);

        var bad = AgentSession.Create("bad").WithMessages(BuildFailedOnlyTurn());
        Assert.Null(TurnTrajectoryExtractor.ExtractSuccessfulTurnSample(bad));
    }

    [Fact]
    public void Extractor_RewardTrajectory_CancelledIsZeroOutcome()
    {
        var session = AgentSession.Create("c").WithMessages(BuildSuccessfulToolTurn());
        var reward = TurnTrajectoryExtractor.ExtractRewardTrajectory(session, TurnOutcomeKind.Cancelled);
        Assert.NotNull(reward);
        Assert.Equal(nameof(TurnOutcomeKind.Cancelled), reward!.Metadata.Outcome);
        Assert.Equal(0.0, reward.Rewards["turn_outcome"]);
        Assert.True(reward.Rewards["has_tools"] > 0);
    }

    [Fact]
    public void RewardLabeler_ClassifiesErrors()
    {
        Assert.Equal("not_found", RewardLabeler.ClassifyError("Tool `x` failed.\nENOENT: path not found"));
        Assert.Equal("permission", RewardLabeler.ClassifyError("Tool `x` failed.\npermission denied"));
        Assert.Equal("timeout", RewardLabeler.ClassifyError("Tool `x` failed.\ntimed out waiting"));
        Assert.Equal("none", RewardLabeler.ClassifyError("Tool `x` succeeded.\nok"));
    }

    [Fact]
    public void RewardLabeler_ToolSuccessRate()
    {
        var labels = RewardLabeler.Label(BuildSuccessfulToolTurn(), TurnOutcomeKind.Completed);
        Assert.Equal(1.0, labels["tool_success_rate"]);
        Assert.Equal(1.0, labels["first_tool_success"]);
        Assert.Equal(0.0, labels["user_correction_needed"]);
    }

    [Fact]
    public void RewardLabeler_UnresolvedFailureNeedsUserCorrection()
    {
        var labels = RewardLabeler.Label(BuildFailedOnlyTurn(), TurnOutcomeKind.Failed);
        Assert.Equal(0.0, labels["tool_success_rate"]);
        Assert.Equal(1.0, labels["user_correction_needed"]);
        Assert.Equal(0.0, labels["error_then_recover"]);
    }

    [Fact]
    public async Task TrainingSampleStore_WritesFailedRewardAndSessionOnce()
    {
        var dir = Path.Combine(Path.GetTempPath(), "athlon-td-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var settings = new TrainingDataSettings
            {
                Enabled = true,
                OutputDirectory = dir,
                SampleRate = 1.0,
                SuccessTurnSampleRate = 1.0,
                CaptureSuccessfulTurns = true,
                CaptureFailedTurns = true,
                CaptureSessionSft = true,
                RedactSecrets = true
            };
            using var store = new TrainingSampleStore(settings, new NoOpLogger());
            var session = AgentSession.Create("sess-1").WithMessages(BuildSuccessfulToolTurn());

            await store.RecordTurnAsync(session, TurnOutcomeKind.Cancelled);
            var rewardFiles = Directory.GetFiles(dir, "reward-trajectories-*.jsonl");
            Assert.NotEmpty(rewardFiles);
            Assert.Contains("Cancelled", await File.ReadAllTextAsync(rewardFiles[0]));

            await store.RecordSessionAsync(session, totalTokens: 42);
            await store.RecordSessionAsync(session, totalTokens: 42);
            var sftFiles = Directory.GetFiles(dir, "sft-traces-*.jsonl");
            Assert.Single(sftFiles);
            var lines = (await File.ReadAllLinesAsync(sftFiles[0]))
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();
            Assert.Single(lines);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task TrainingSampleStore_RedactsHomePath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "athlon-td-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var settings = new TrainingDataSettings
            {
                Enabled = true,
                OutputDirectory = dir,
                SampleRate = 1.0,
                SuccessTurnSampleRate = 1.0,
                CaptureSuccessfulTurns = true,
                RedactSecrets = true
            };
            using var store = new TrainingSampleStore(settings, new NoOpLogger());
            var session = AgentSession.Create("redact").WithMessages(
            [
                ChatMessage.Create(MessageRole.User, "read /Users/alice/secret.txt"),
                ChatMessage.Create(
                    MessageRole.Assistant,
                    string.Empty,
                    toolCalls: [new AgentToolCall("c1", "file_read", new Dictionary<string, string> { ["path"] = "/Users/alice/secret.txt" })]),
                ChatMessage.Create(
                    MessageRole.Tool,
                    ModelMessageBuilder.FormatToolResult(
                        new AgentToolCall("c1", "file_read", new Dictionary<string, string>()),
                        ToolResult.Success("ok", "content from /Users/alice/secret.txt")))
            ]);

            await store.RecordTurnAsync(session, TurnOutcomeKind.Completed);
            var text = await File.ReadAllTextAsync(Directory.GetFiles(dir, "sft-traces-*.jsonl")[0]);
            Assert.DoesNotContain("/Users/alice", text);
            Assert.Contains("<home>", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task AttemptEventRecorder_WritesAttemptsJsonl()
    {
        var root = Path.Combine(Path.GetTempPath(), "athlon-att-" + Guid.NewGuid().ToString("N"));
        var paths = new FlywheelTestPaths(root);
        paths.EnsureCreated();
        var recorder = new AttemptEventRecorder(paths, new AppSettings
        {
            TrainingData = new TrainingDataSettings { CaptureAttempts = true }
        });

        var sessionId = "s1";
        await recorder.AppendAttemptEventAsync(
            sessionId,
            new AgentAttemptEvent(
                DateTimeOffset.UtcNow,
                "a1",
                sessionId,
                "t1",
                AgentAttemptKind.Tool,
                ModelCallPurpose.Chat,
                "file_read",
                null,
                "model",
                10,
                2,
                "ok",
                null,
                12));

        var path = Path.Combine(paths.SessionsPath, sessionId, "attempts.jsonl");
        Assert.True(File.Exists(path));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.Equal("file_read", doc.RootElement.GetProperty("Tool").GetString());

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
    }

    private static List<ChatMessage> BuildCorrectionMessages(bool sameTool)
    {
        var failCall = new AgentToolCall("fail1", "file_read", new Dictionary<string, string> { ["path"] = "a" });
        var successName = sameTool ? "file_read" : "grep_files";
        var successCall = new AgentToolCall("ok1", successName, new Dictionary<string, string> { ["path"] = "b" });

        return
        [
            ChatMessage.Create(MessageRole.User, "find the config"),
            ChatMessage.Create(MessageRole.Assistant, string.Empty, toolCalls: [failCall]),
            ChatMessage.Create(
                MessageRole.Tool,
                ModelMessageBuilder.FormatToolResult(failCall, ToolResult.Failure("missing", "path not found"))),
            ChatMessage.Create(MessageRole.User, sameTool ? "try the other path" : "use grep instead"),
            ChatMessage.Create(MessageRole.Assistant, string.Empty, toolCalls: [successCall]),
            ChatMessage.Create(
                MessageRole.Tool,
                ModelMessageBuilder.FormatToolResult(successCall, ToolResult.Success("found", "ok"))),
            ChatMessage.Create(MessageRole.Assistant, "done")
        ];
    }

    private static List<ChatMessage> BuildSuccessfulToolTurn()
    {
        var call = new AgentToolCall("c1", "file_read", new Dictionary<string, string> { ["path"] = "x" });
        return
        [
            ChatMessage.Create(MessageRole.User, "read x"),
            ChatMessage.Create(MessageRole.Assistant, string.Empty, toolCalls: [call]),
            ChatMessage.Create(
                MessageRole.Tool,
                ModelMessageBuilder.FormatToolResult(call, ToolResult.Success("ok", "body"))),
            ChatMessage.Create(MessageRole.Assistant, "here it is")
        ];
    }

    private static List<ChatMessage> BuildFailedOnlyTurn()
    {
        var call = new AgentToolCall("c1", "file_read", new Dictionary<string, string> { ["path"] = "x" });
        return
        [
            ChatMessage.Create(MessageRole.User, "read x"),
            ChatMessage.Create(MessageRole.Assistant, string.Empty, toolCalls: [call]),
            ChatMessage.Create(
                MessageRole.Tool,
                ModelMessageBuilder.FormatToolResult(call, ToolResult.Failure("missing", "ENOENT")))
        ];
    }

    private sealed class FlywheelTestPaths(string root) : IAppPathProvider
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
            Directory.CreateDirectory(RootPath);
            Directory.CreateDirectory(SessionsPath);
        }

        public string ResolveSkillPath(string path) =>
            string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)
                ? path
                : Path.Combine(SkillsPath, path);
    }
}
