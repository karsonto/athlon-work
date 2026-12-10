using Athlon.Agent.Core;
using Athlon.Agent.Core.SubAgents;

namespace Athlon.Agent.Infrastructure.SubAgents;

public sealed class SubAgentRunTool(
    AppSettings settings,
    Lazy<ISubAgentSessionManager> sessionManager,
    IActiveAgentSessionContext activeSessionContext) : IAgentTool, ISubAgentTool, IExcludedFromChildAgentToolkit
{
    private readonly SessionsSpawnTool _spawn = new(settings, sessionManager, activeSessionContext);
    private readonly SessionsSendTool _send = new(settings, sessionManager, activeSessionContext);

    public ToolDefinition Definition => new(
        Name: "subagent_run",
        Description:
            "Spawn a sub-agent or send a follow-up message to an existing sub-agent. "
            + "action=spawn: create (or reuse by label) a child session (requires role, optional message/label/timeout_seconds); "
            + "action=send: send a message to an existing child session (requires message and either session_key or label). "
            + "timeout_seconds=0 runs asynchronously and returns task_id.",
        ParametersSchema: ToolSchema.Object()
            .String("action", "Sub-agent execution action.", required: true, enumValues: ["spawn", "send"])
            .String("role", "Child agent role/responsibilities (required for action=spawn).", minLength: 1)
            .String("session_key", "Stable key from spawn (sub:parent:child) for action=send.")
            .String("label", "Stable label to reuse on spawn or look up on send.")
            .String("message", "Task message (optional for spawn, required for send).", minLength: 1)
            .Integer("timeout_seconds", "Sync wait in seconds (0 = async background task).", minimum: 0, maximum: 3600)
            .Build(),
        Group: ToolGroup.SubAgent);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "spawn" => _spawn.InvokeAsync(invocation, cancellationToken),
            "send" => _send.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: spawn, send."))
        };
    }
}

public sealed class SubAgentInspectTool(
    AppSettings settings,
    Lazy<ISubAgentSessionManager> sessionManager,
    IActiveAgentSessionContext activeSessionContext) : IAgentTool, ISubAgentTool, IExcludedFromChildAgentToolkit, IParallelizableAgentTool
{
    private readonly SessionsListTool _list = new(settings, sessionManager, activeSessionContext);
    private readonly SessionsHistoryTool _history = new(settings, sessionManager, activeSessionContext);
    private readonly SessionsPendingCompletionsTool _pending = new(settings, sessionManager, activeSessionContext);
    private readonly SubAgentTaskOutputTool _taskOutput = new(settings, sessionManager, activeSessionContext);

    public ToolDefinition Definition => new(
        Name: "subagent_inspect",
        Description:
            "Inspect sub-agent sessions and async background task results. "
            + "action=list: list sub-agent sessions for the current parent session; "
            + "action=history: read recent transcript lines from a sub-agent (requires session_key, optional limit); "
            + "action=pending_completions: drain completed async sub-agent runs (optional limit); "
            + "action=task_output: retrieve result of an async task by task_id (requires task_id).",
        ParametersSchema: ToolSchema.Object()
            .String("action", "Sub-agent inspection action.", required: true, enumValues: ["list", "history", "pending_completions", "task_output"])
            .String("session_key", "Session key for action=history.", minLength: 1)
            .String("task_id", "Task id for action=task_output.", minLength: 1)
            .Integer("limit", "Max entries to return (default 20 for history, 5 for pending_completions).", minimum: 1, maximum: 200)
            .Build(),
        Group: ToolGroup.SubAgent);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "list" => _list.InvokeAsync(invocation, cancellationToken),
            "history" => _history.InvokeAsync(invocation, cancellationToken),
            "pending_completions" => _pending.InvokeAsync(invocation, cancellationToken),
            "task_output" => _taskOutput.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: list, history, pending_completions, task_output."))
        };
    }
}
