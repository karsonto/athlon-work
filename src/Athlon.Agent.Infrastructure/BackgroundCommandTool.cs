using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure;

/// <summary>Merged background execute_command control: await/status and kill.</summary>
public sealed class BackgroundCommandTool(
    BackgroundCommandRegistry backgroundCommands,
    IActiveAgentSessionContext sessionContext) : IAgentTool, ILocalWorkspaceTool
{
    private readonly CommandAwaitTool _await = new(backgroundCommands, sessionContext);
    private readonly CommandKillTool _kill = new(backgroundCommands, sessionContext);

    public ToolDefinition Definition { get; } = new(
        "background_command",
        "Control a background execute_command process by command_id. "
            + "action=await: wait for exit/timeout or read current status (block_until_ms 0 = status only; optional pattern returns early on match); "
            + "action=kill: stop the process tree.",
        ToolSchema.Object()
            .String("action", "Background command action.", required: true, enumValues: ["await", "kill"])
            .String("command_id", "command_id returned when the command was backgrounded", required: true, minLength: 1)
            .Integer(
                "block_until_ms",
                $"For action=await: how long to wait in milliseconds (default {BackgroundCommandRegistry.DefaultBlockUntilMs}, 0 = status only)",
                defaultValue: BackgroundCommandRegistry.DefaultBlockUntilMs,
                minimum: 0,
                maximum: BackgroundCommandRegistry.MaxBlockUntilMs)
            .String("pattern", "For action=await: optional regular expression matched against the combined output")
            .Build(),
        RequiresApproval: false,
        Group: ToolGroup.Builtin);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "await" => _await.InvokeAsync(invocation, cancellationToken),
            "kill" => _kill.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: await, kill."))
        };
    }
}
