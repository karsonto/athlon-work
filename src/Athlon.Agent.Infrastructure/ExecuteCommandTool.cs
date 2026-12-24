using System.Diagnostics;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Sso;

namespace Athlon.Agent.Infrastructure;

public sealed class ExecuteCommandTool : IAgentTool, ILocalWorkspaceTool
{
    public const int DefaultTimeoutSeconds = 3600;
    public const int MaxTimeoutSeconds = 3600;
    public const int MaxCapturedOutputChars = 200_000;

    private readonly AppSettings _settings;
    private readonly ICredentialStore _credentialStore;
    private readonly IImpSsoSessionStore _ssoSessionStore;
    private readonly WorkspaceGuard _guard;
    private readonly AuditLogService _audit;
    private readonly ExecuteCommandProcessRegistry _processRegistry;
    private readonly BackgroundCommandRegistry _backgroundCommands;
    private readonly IActiveAgentSessionContext _sessionContext;
    private readonly BackgroundCommandTool _background;

    public ExecuteCommandTool(
        AppSettings settings,
        ICredentialStore credentialStore,
        IImpSsoSessionStore ssoSessionStore,
        WorkspaceGuard guard,
        AuditLogService audit,
        ExecuteCommandProcessRegistry processRegistry,
        BackgroundCommandRegistry backgroundCommands,
        IActiveAgentSessionContext sessionContext)
    {
        _settings = settings;
        _credentialStore = credentialStore;
        _ssoSessionStore = ssoSessionStore;
        _guard = guard;
        _audit = audit;
        _processRegistry = processRegistry;
        _backgroundCommands = backgroundCommands;
        _sessionContext = sessionContext;
        _background = new BackgroundCommandTool(backgroundCommands, sessionContext);
    }

    public ToolDefinition Definition { get; } = new(
        "execute_command",
        ToolDescriptions.ExecuteCommandLocal(
            BackgroundCommandRegistry.DefaultBlockUntilMs,
            DefaultTimeoutSeconds,
            MaxTimeoutSeconds),
        ToolSchema.Object()
            .String("action", "Shell action (default run).", enumValues: ["run", "await", "kill"])
            .String("command", "Command line for action=run (quote paths that contain spaces or non-ASCII characters)", minLength: 1)
            .String("cwd", ToolPathDescriptions.OptionalWorkspaceRelativeCwd)
            .Integer("timeout", $"Hard stop in seconds for action=run (default {DefaultTimeoutSeconds}, max {MaxTimeoutSeconds})", defaultValue: DefaultTimeoutSeconds, minimum: 1, maximum: MaxTimeoutSeconds)
            .Integer(
                "block_until_ms",
                $"For action=run: how long to wait before returning control (default {BackgroundCommandRegistry.DefaultBlockUntilMs}, 0 = background immediately). For action=await: wait window (0 = status only).",
                defaultValue: BackgroundCommandRegistry.DefaultBlockUntilMs,
                minimum: 0,
                maximum: BackgroundCommandRegistry.MaxBlockUntilMs)
            .String("command_id", "command_id for action=await|kill", minLength: 1)
            .String("pattern", "For action=await: optional regular expression matched against the combined output")
            .Build(),
        RequiresApproval: true,
        Group: ToolGroup.Builtin,
        MaxOutputChars: MaxCapturedOutputChars,
        InvocationPolicy: ToolInvocationPolicy.Ask);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        if (string.IsNullOrWhiteSpace(action) || string.Equals(action, "run", StringComparison.OrdinalIgnoreCase))
        {
            return RunAsync(invocation, cancellationToken);
        }

        if (string.Equals(action, "await", StringComparison.OrdinalIgnoreCase)
            || string.Equals(action, "kill", StringComparison.OrdinalIgnoreCase))
        {
            return _background.InvokeAsync(invocation, cancellationToken);
        }

        return Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: run, await, kill."));
    }

    private async Task<ToolResult> RunAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetRequired(invocation, "command", out var command, out var error))
        {
            return error;
        }

        if (CommandDenyListMatcher.IsDenied(command, _settings.ToolPermissions.CommandDenyList))
        {
            return ToolResult.Failure(
                "Command denied",
                $"Command is blocked by the deny list: {command}. Do not retry with a different spelling or workaround; ask the user first.");
        }

        if (!ToolArguments.TryResolveWorkingDirectory(invocation, _guard, out var cwd, out error))
        {
            return error;
        }

        var timeoutSeconds = Math.Clamp(
            ToolArguments.GetInt32(invocation, "timeout", DefaultTimeoutSeconds),
            1,
            MaxTimeoutSeconds);
        var timeoutMs = timeoutSeconds * 1000L;
        var blockUntilMs = (int)Math.Min(
            timeoutMs,
            Math.Clamp(
                ToolArguments.GetInt32(invocation, "block_until_ms", BackgroundCommandRegistry.DefaultBlockUntilMs),
                0,
                BackgroundCommandRegistry.MaxBlockUntilMs));
        // Backgrounding is only a successful handoff when control returns strictly
        // before the hard stop. A block window clamped to the timeout races the
        // kill and must not report success for a command that is timing out.
        var backgroundBeforeTimeout = blockUntilMs < timeoutMs;

        var sessionId = string.IsNullOrWhiteSpace(_sessionContext.SessionId) ? "local" : _sessionContext.SessionId;
        if (_backgroundCommands.RunningCount(sessionId) >= BackgroundCommandRegistry.MaxPerSession)
        {
            return ToolResult.Failure(
                "Too many background commands",
                $"This session already has {BackgroundCommandRegistry.MaxPerSession} background commands. Call execute_command (action=kill) before starting another.");
        }

        var startInfo = new ProcessStartInfo("cmd.exe", "/c " + WindowsCmdEncoding.WrapCommandForUtf8(command))
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        WindowsCmdEncoding.ApplyTo(startInfo);
        await ExecuteCommandEnvironment
            .ApplyAsync(startInfo, _credentialStore, _settings, _ssoSessionStore, cancellationToken)
            .ConfigureAwait(false);

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("Process.Start returned null.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolResult.Failure("Failed to start process", ex.Message);
        }

        _processRegistry.Register(process);
        var killRegistration = cancellationToken.Register(() => ProcessKillHelper.KillProcessTree(process));
        var hardTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var blockTimeout = new CancellationTokenSource();
        var mirrorOutput = 1;
        var stdout = new SharedOutputBuffer(MaxCapturedOutputChars);
        var stderr = new SharedOutputBuffer(MaxCapturedOutputChars);
        var stdoutTask = ReadStreamAsync(process.StandardOutput.BaseStream, stdout, () => Volatile.Read(ref mirrorOutput) == 1);
        var stderrTask = ReadStreamAsync(process.StandardError.BaseStream, stderr, () => Volatile.Read(ref mirrorOutput) == 1);
        var backgrounded = false;
        Task? blockDelay = backgroundBeforeTimeout
            ? Task.Delay(blockUntilMs, blockTimeout.Token)
            : null;

        var sw = Stopwatch.StartNew();
        try
        {
            var userDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var userRegistration = cancellationToken.Register(() => userDone.TrySetResult());
            var hardDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var hardRegistration = hardTimeout.Token.Register(() => hardDone.TrySetResult());
            var exitTask = process.WaitForExitAsync(CancellationToken.None);
            if (blockDelay is null)
            {
                await Task.WhenAny(exitTask, hardDone.Task, userDone.Task).ConfigureAwait(false);
            }
            else
            {
                await Task.WhenAny(exitTask, blockDelay, hardDone.Task, userDone.Task).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                ProcessKillHelper.KillProcessTree(process);
                throw new OperationCanceledException(cancellationToken);
            }

            var hardStopReached = hardTimeout.IsCancellationRequested || sw.ElapsedMilliseconds >= timeoutMs;
            if (process.HasExited)
            {
                await DrainAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                var content = SharedOutputBuffer.Combine(stdout.ToString(), stderr.ToString());
                var exitCode = process.ExitCode;
                await _audit.WriteAsync(
                    "execute_command",
                    new { command, cwd, exitCode, elapsedMs = sw.ElapsedMilliseconds },
                    CancellationToken.None).ConfigureAwait(false);
                return exitCode == 0
                    ? ToolResult.Success($"Command exited 0 in {sw.ElapsedMilliseconds}ms", content, sw.Elapsed)
                    : FailedCommand(command, exitCode, content, sw.Elapsed);
            }

            if (hardStopReached || !backgroundBeforeTimeout)
            {
                ProcessKillHelper.KillProcessTree(process);
                await DrainAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                var partial = SharedOutputBuffer.Combine(stdout.ToString(), stderr.ToString());
                var timeoutMessage = $"Command exceeded {timeoutSeconds}s timeout.";
                await _audit.WriteAsync(
                    "execute_command",
                    new { command, cwd, timedOut = true, elapsedMs = sw.ElapsedMilliseconds },
                    CancellationToken.None).ConfigureAwait(false);
                return ToolResult.Failure(
                    "Command timed out",
                    string.IsNullOrWhiteSpace(partial) ? timeoutMessage : timeoutMessage + Environment.NewLine + partial,
                    sw.Elapsed);
            }

            killRegistration.Dispose();
            Volatile.Write(ref mirrorOutput, 0);
            var commandId = IdGen.NewId();
            backgrounded = _backgroundCommands.TryAdopt(new BackgroundCommandStart
            {
                CommandId = commandId,
                SessionId = sessionId,
                Process = process,
                Stdout = stdout,
                Stderr = stderr,
                StdoutTask = stdoutTask,
                StderrTask = stderrTask,
                HardTimeout = hardTimeout
            });
            if (!backgrounded)
            {
                ProcessKillHelper.KillProcessTree(process);
                return ToolResult.Failure(
                    "Too many background commands",
                    $"This session already has {BackgroundCommandRegistry.MaxPerSession} background commands. Call execute_command (action=kill) before starting another.");
            }

            var output = SharedOutputBuffer.Combine(stdout.ToString(), stderr.ToString());
            var body =
                $"command_id: {commandId}\n" +
                $"pid: {process.Id}\n" +
                "status: running\n" +
                "The process is still running. The exit code is not known yet.\n" +
                "Call execute_command with action=await to wait or read output, or action=kill to stop it.\n" +
                (string.IsNullOrWhiteSpace(output) ? "(no output yet)" : output);
            await _audit.WriteAsync(
                "execute_command",
                new { command, cwd, backgrounded = true, commandId, pid = process.Id, elapsedMs = sw.ElapsedMilliseconds },
                CancellationToken.None).ConfigureAwait(false);
            return ToolResult.Success("Command is running in the background", body, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            ProcessKillHelper.KillProcessTree(process);
            throw;
        }
        finally
        {
            killRegistration.Dispose();
            if (blockDelay is not null)
            {
                if (!BlockDelayCompleted(blockDelay))
                {
                    blockTimeout.Cancel();
                }

                Observe(blockDelay);
            }

            blockTimeout.Dispose();
            if (!backgrounded)
            {
                _processRegistry.Unregister(process);
                hardTimeout.Cancel();
                hardTimeout.Dispose();
            }
        }
    }

    private static ToolResult FailedCommand(string command, int exitCode, string content, TimeSpan elapsed)
    {
        // ToolResult.Failure stores the body only on Error, which drops the command text from
        // Content. Callers (and the model formatter's Content-first read) need the readable output.
        var text = string.IsNullOrWhiteSpace(content)
            ? $"'{command}' failed with exit code {exitCode}."
            : content;
        return new ToolResult(false, "Command failed", text, text, elapsed);
    }

    private static bool BlockDelayCompleted(Task blockDelay) =>
        blockDelay.IsCompleted && !blockDelay.IsCanceled && !blockDelay.IsFaulted;

    private static void Observe(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task DrainAsync(Task stdoutTask, Task stderrTask)
    {
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Keep the output captured so far.
        }
    }

    private static Task ReadStreamAsync(Stream stream, SharedOutputBuffer accumulator, Func<bool> mirror) =>
        ProcessConsoleStreamReader.ReadLinesAsync(
            stream,
            line =>
            {
                var captured = accumulator.AppendLine(line);
                if (captured && mirror())
                {
                    AmbientToolOutputStream.CurrentStream?.WriteLine(line);
                }
            },
            CancellationToken.None);
}
