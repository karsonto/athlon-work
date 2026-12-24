using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

[Trait("Category", TestCategories.Integration)]
[Trait("Category", TestCategories.UsesShell)]
public sealed class ExecuteCommandToolTests
{
    [Fact]
    public async Task InvokeAsync_SuccessfulCommand_ReturnsStdout()
    {
        var tool = CreateTool();
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string> { ["command"] = "echo hello-athlon" }));

        Assert.True(result.Succeeded, result.Error ?? result.Summary);
        Assert.Contains("hello-athlon", result.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_TimesOut_ReturnsFailureWithoutThrowing()
    {
        var tool = CreateTool();
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "ping -n 6 127.0.0.1 >nul",
                ["timeout"] = "1"
            }));

        Assert.False(result.Succeeded);
        Assert.Contains("timed out", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_UserCancel_ThrowsOperationCanceledException()
    {
        var tool = CreateTool();
        using var cts = new CancellationTokenSource();
        var invokeTask = tool.InvokeAsync(
            new ToolInvocation(
                "execute_command",
                new Dictionary<string, string>
                {
                    ["command"] = "timeout /t 30 /nobreak >nul",
                    ["timeout"] = "60"
                }),
            cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invokeTask);
    }

    [Fact]
    public async Task InvokeAsync_InvalidWorkingDirectory_ReturnsFailureWithoutThrowing()
    {
        var tool = CreateTool();
        var missingDir = Path.Combine(Path.GetTempPath(), "athlon-missing-cwd-" + Guid.NewGuid().ToString("N"));
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "echo hello",
                ["cwd"] = missingDir
            }));

        Assert.False(result.Succeeded);
        Assert.Contains("working directory", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_DeniedCommand_ReturnsFailure()
    {
        var tool = CreateTool();
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string> { ["command"] = "del /s /q C:\\temp" }));

        Assert.False(result.Succeeded);
        Assert.Equal("Command denied", result.Summary);
        Assert.Contains("ask the user first", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DefaultAndMaxTimeout_AreOneHour()
    {
        Assert.Equal(3600, ExecuteCommandTool.DefaultTimeoutSeconds);
        Assert.Equal(3600, ExecuteCommandTool.MaxTimeoutSeconds);
        Assert.Equal(30_000, BackgroundCommandRegistry.DefaultBlockUntilMs);
    }

    [Fact]
    public async Task InvokeAsync_WithWorkspace_DefaultsCwdToWorkspaceRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"athlon-exec-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var tool = CreateTool(root);
            var result = await tool.InvokeAsync(new ToolInvocation(
                "execute_command",
                new Dictionary<string, string> { ["command"] = "cd" }));

            Assert.True(result.Succeeded, result.Error ?? result.Summary);
            Assert.Contains(Path.GetFileName(root), result.Content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_WithWorkspace_AllowsCwdUnderSkillsDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"athlon-exec-skills-{Guid.NewGuid():N}");
        var workspaceRoot = Path.Combine(root, "workspace");
        var appDataRoot = Path.Combine(root, ".athlon-agent");
        var skillDir = Path.Combine(appDataRoot, "skills", "demo-skill");
        Directory.CreateDirectory(workspaceRoot);
        Directory.CreateDirectory(skillDir);
        try
        {
            var tool = CreateTool(workspaceRoot, appDataRoot);
            var result = await tool.InvokeAsync(new ToolInvocation(
                "execute_command",
                new Dictionary<string, string>
                {
                    ["command"] = "cd",
                    ["cwd"] = skillDir
                }));

            Assert.True(result.Succeeded, result.Error ?? result.Summary);
            Assert.Contains("demo-skill", result.Content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_LargeOutput_TruncatesCapturedContent()
    {
        var tool = CreateTool();
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "for /L %i in (1,1,5000) do @echo 01234567890123456789012345678901234567890123456789",
                ["timeout"] = "30"
            }));

        Assert.True(result.Succeeded, result.Error ?? result.Summary);
        var content = Assert.IsType<string>(result.Content);
        Assert.Contains("Output truncated", content, StringComparison.OrdinalIgnoreCase);
        Assert.True(content.Length < ExecuteCommandTool.MaxCapturedOutputChars + 1_000);
    }

    [Fact]
    public async Task InvokeAsync_WithWorkspace_ResolvesRelativeCwd()
    {
        var root = Path.Combine(Path.GetTempPath(), $"athlon-exec-sub-{Guid.NewGuid():N}");
        var subDir = Path.Combine(root, "docs", "中文目录");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(subDir, "marker.txt"), "ok");
        try
        {
            var tool = CreateTool(root);
            var result = await tool.InvokeAsync(new ToolInvocation(
                "execute_command",
                new Dictionary<string, string>
                {
                    ["command"] = "type marker.txt",
                    ["cwd"] = @"docs\中文目录"
                }));

            Assert.True(result.Succeeded, result.Error ?? result.Content);
            Assert.Contains("ok", result.Content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_Utf8Console_ReturnsChineseStdout()
    {
        var root = Path.Combine(Path.GetTempPath(), $"athlon-utf8-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "msg.txt"), "你好Athlon", System.Text.Encoding.UTF8);
        try
        {
            var tool = CreateTool(root);
            var result = await tool.InvokeAsync(new ToolInvocation(
                "execute_command",
                new Dictionary<string, string> { ["command"] = "type msg.txt" }));

            Assert.True(result.Succeeded, result.Error ?? result.Summary);
            Assert.Contains("你好Athlon", result.Content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_UnknownCommand_ReturnsReadableErrorWithoutReplacementCharacters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tool = CreateTool();
        var unknownCommand = $"athlon-missing-cmd-{Guid.NewGuid():N}";
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string> { ["command"] = unknownCommand }));

        Assert.False(result.Succeeded);
        Assert.Contains(unknownCommand, result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\uFFFD", result.Content);
    }

    [Fact]
    public async Task InvokeAsync_BlockUntilElapsed_KeepsProcessAliveUntilCommandKill()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var harness = CreateHarness();
        harness.Sessions.SetSession("block-session");
        var started = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "ping -n 30 127.0.0.1 >nul",
                ["block_until_ms"] = "200"
            }));

        Assert.True(started.Succeeded, started.Error ?? started.Summary);
        Assert.Contains("status: running", started.Content, StringComparison.Ordinal);
        var commandId = CommandId(started.Content);
        var immediate = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["action"] = "await",
                ["command_id"] = commandId,
                ["block_until_ms"] = "0"
            }));
        Assert.Contains("status: running", immediate.Content, StringComparison.Ordinal);

        var killed = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["action"] = "kill",
                ["command_id"] = commandId
            }));
        Assert.True(killed.Succeeded, killed.Error ?? killed.Summary);

        var finished = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["action"] = "await",
                ["command_id"] = commandId,
                ["block_until_ms"] = "10000"
            }));
        Assert.Contains("command_id: " + commandId, finished.Error ?? finished.Content, StringComparison.Ordinal);
        Assert.Contains("killed", (finished.Error ?? finished.Content) ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BackgroundCommand_ExitAppearsInRuntimeContext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var harness = CreateHarness();
        var session = AgentSession.Create("background-exit");
        harness.Sessions.SetSession(session.Id);
        var started = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "ping -n 2 127.0.0.1",
                ["block_until_ms"] = "100"
            }));

        Assert.True(started.Succeeded, started.Error ?? started.Summary);
        if (!started.Content!.Contains("status: running", StringComparison.Ordinal))
        {
            Assert.Contains("exited 0", started.Summary, StringComparison.OrdinalIgnoreCase);
            return;
        }

        var commandId = CommandId(started.Content);

        var finished = await harness.Execute.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["action"] = "await",
                ["command_id"] = commandId,
                ["block_until_ms"] = "15000"
            }));
        var finishedText = finished.Content ?? finished.Error ?? string.Empty;
        Assert.Contains("exit_code: 0", finishedText, StringComparison.Ordinal);

        var builder = new StringBuilder();
        new BackgroundCommandPromptContributor(harness.Registry, new AgentRunContextAccessor())
            .Append(builder, new EnvironmentPromptContext
            {
                Session = session,
                Tools = Array.Empty<ToolDefinition>(),
                SkillsDirectory = @"C:\skills",
                Host = new PromptTestHelpers.FakeHostEnvironment(@"C:\skills", @"C:\app"),
                PromptSettings = new PromptSettings()
            });
        var reminder = builder.ToString();
        Assert.Contains(commandId, reminder, StringComparison.Ordinal);
        Assert.Contains("exit_code: 0", reminder, StringComparison.Ordinal);
    }

    private static string CommandId(string? content)
    {
        const string prefix = "command_id: ";
        var line = Assert.IsType<string>(content)
            .Split('\n')
            .First(item => item.StartsWith(prefix, StringComparison.Ordinal));
        return line[prefix.Length..].Trim();
    }

    [Fact]
    public async Task InvokeAsync_InjectsConfiguredApiKeyIntoChildEnvironment()
    {
        var credentials = new DictionaryCredentialStore();
        await credentials.SaveSecretAsync(ModelSettings.ApiKeySecretName, "sk-test-execute-command");
        var settings = new AppSettings
        {
            Model =
            {
                Endpoint = "https://example.test/v1",
                ModelName = "test-model"
            }
        };
        var tool = CreateTool(settings: settings, credentials: credentials);
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "echo KEY=%ATHLON_API_KEY%& echo OPENAI=%OPENAI_API_KEY%& echo EP=%ATHLON_ENDPOINT%& echo MODEL=%ATHLON_MODEL%"
            }));

        Assert.True(result.Succeeded, result.Error ?? result.Summary);
        Assert.Contains("KEY=sk-test-execute-command", result.Content, StringComparison.Ordinal);
        Assert.Contains("OPENAI=sk-test-execute-command", result.Content, StringComparison.Ordinal);
        Assert.Contains("EP=https://example.test/v1", result.Content, StringComparison.Ordinal);
        Assert.Contains("MODEL=test-model", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_InjectsSsoUserIntoChildEnvironment()
    {
        var settings = new AppSettings { Sso = { Enabled = true } };
        var sso = new FakeSsoSessionStore(new ImpSsoSession
        {
            UserId = "u-42",
            DisplayName = "Karson",
            LoggedInAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        });
        var tool = CreateTool(settings: settings, ssoSessionStore: sso);
        var result = await tool.InvokeAsync(new ToolInvocation(
            "execute_command",
            new Dictionary<string, string>
            {
                ["command"] = "echo UID=%ATHLON_USER_ID%& echo NAME=%ATHLON_USER_NAME%"
            }));

        Assert.True(result.Succeeded, result.Error ?? result.Summary);
        Assert.Contains("UID=u-42", result.Content, StringComparison.Ordinal);
        Assert.Contains("NAME=Karson", result.Content, StringComparison.Ordinal);
    }

    private static ExecuteCommandTool CreateTool(
        string? workspaceRoot = null,
        string? appDataRoot = null,
        AppSettings? settings = null,
        ICredentialStore? credentials = null,
        IImpSsoSessionStore? ssoSessionStore = null) =>
        CreateHarness(workspaceRoot, appDataRoot, settings, credentials, ssoSessionStore).Execute;

    private static CommandHarness CreateHarness(
        string? workspaceRoot = null,
        string? appDataRoot = null,
        AppSettings? settings = null,
        ICredentialStore? credentials = null,
        IImpSsoSessionStore? ssoSessionStore = null)
    {
        var root = appDataRoot
            ?? Path.Combine(Path.GetTempPath(), $".athlon-agent-exec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var paths = new TestPathProvider(root);
        var logger = new NoOpLogger();
        var audit = new AuditLogService(paths, new JsonFileStore());
        var context = new ActiveWorkspaceContext();
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            context.SetWorkspace(workspaceRoot);
        }

        settings ??= new AppSettings();
        credentials ??= new EmptyCredentialStore();
        ssoSessionStore ??= new FakeSsoSessionStore(session: null);
        var guard = new WorkspaceGuard(context, new AgentRunContextAccessor(), settings, paths);
        var processes = new ExecuteCommandProcessRegistry();
        var registry = new BackgroundCommandRegistry(processes);
        var sessions = new ActiveAgentSessionContext();
        return new CommandHarness(
            new ExecuteCommandTool(
                settings,
                credentials,
                ssoSessionStore,
                guard,
                audit,
                processes,
                registry,
                sessions),
            registry,
            sessions);
    }

    private sealed class FakeSsoSessionStore(ImpSsoSession? session) : IImpSsoSessionStore
    {
        public ImpSsoSession? GetCachedSession() => session;

        public void SaveSession(ImpSsoSession session) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool IsExpired(ImpSsoSession session) => session.IsExpired(DateTimeOffset.UtcNow);
    }

    private sealed class EmptyCredentialStore : ICredentialStore
    {
        public Task SaveSecretAsync(string name, string secret, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> HasSecretAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task DeleteSecretAsync(string name, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class DictionaryCredentialStore : ICredentialStore
    {
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

        public Task SaveSecretAsync(string name, string secret, CancellationToken cancellationToken = default)
        {
            _secrets[name] = secret;
            return Task.CompletedTask;
        }

        public Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(_secrets.TryGetValue(name, out var value) ? value : null);

        public Task<bool> HasSecretAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(_secrets.ContainsKey(name));

        public Task DeleteSecretAsync(string name, CancellationToken cancellationToken = default)
        {
            _secrets.Remove(name);
            return Task.CompletedTask;
        }
    }

    private sealed record CommandHarness(
        ExecuteCommandTool Execute,
        BackgroundCommandRegistry Registry,
        ActiveAgentSessionContext Sessions);

    private sealed class NoOpLogger : IAppLogger
    {
        public void Debug(string messageTemplate, params object[] values) { }
        public void Information(string messageTemplate, params object[] values) { }
        public void Warning(string messageTemplate, params object[] values) { }
        public void Error(Exception exception, string messageTemplate, params object[] values) { }
        public IAppLogger ForContext(string sourceContext) => this;
    }

    private sealed class TestPathProvider(string rootPath) : IAppPathProvider
    {
        public string RootPath { get; } = rootPath;
        public string ConfigPath => Path.Combine(rootPath, "config");
        public string SessionsPath => Path.Combine(rootPath, "sessions");
        public string AuditPath => Path.Combine(rootPath, "audit");
        public string LogsPath => Path.Combine(rootPath, "logs");
        public string CredentialsPath => Path.Combine(rootPath, "credentials");
        public string SkillsPath => Path.Combine(rootPath, "skills");
        public void EnsureCreated() => Directory.CreateDirectory(rootPath);
        public string ResolveSkillPath(string path) =>
            string.IsNullOrWhiteSpace(path) ? path : Path.Combine(SkillsPath, path);
    }
}
