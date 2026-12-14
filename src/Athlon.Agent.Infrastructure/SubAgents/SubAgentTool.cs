using Athlon.Agent.Core;
using Athlon.Agent.Core.SubAgents;

namespace Athlon.Agent.Infrastructure.SubAgents;

/// <summary>Merged sub-agent spawn/send + inspect/poll surface.</summary>
public sealed class SubAgentTool(
    AppSettings settings,
    Lazy<ISubAgentSessionManager> sessionManager,
    IActiveAgentSessionContext activeSessionContext,
    SubAgentCardRegistry cards,
    ISubAgentRunControl runs) : IAgentTool, ISubAgentTool, IExcludedFromChildAgentToolkit, IParallelizableAgentTool
{
    private readonly SubAgentRunTool _run = new(settings, sessionManager, activeSessionContext);
    private readonly SubAgentInspectTool _inspect = new(settings, sessionManager, activeSessionContext);

    public ToolDefinition Definition => new(
        Name: "subagent",
        Description:
            "Orchestrate sub-agents. "
            + "action=spawn: create (or reuse by label) a child session (requires role, optional message/label/timeout_seconds); "
            + "action=send: send a message to an existing child (requires message and session_key or label); "
            + "action=list: list child sessions; "
            + "action=history: read transcript lines (requires session_key, optional limit); "
            + "action=pending_completions: drain completed async runs (optional limit); "
            + "action=task_output: retrieve async task result (requires task_id). "
            + "timeout_seconds=0 on spawn runs asynchronously and returns task_id.",
        ParametersSchema: ToolSchema.Object()
            .String(
                "action",
                "Sub-agent operation.",
                required: true,
                enumValues: ["spawn", "send", "list", "history", "pending_completions", "task_output"])
            .String("role", "Child agent role/responsibilities (required for action=spawn).", minLength: 1)
            .String("session_key", "Stable key from spawn (sub:parent:child) for send/history.")
            .String("label", "Stable label to reuse on spawn or look up on send.")
            .String("message", "Task message (optional for spawn, required for send).", minLength: 1)
            .Integer("timeout_seconds", "Sync wait in seconds for spawn (0 = async background task).", minimum: 0, maximum: 3600)
            .String("task_id", "Task id for action=task_output.", minLength: 1)
            .Integer("limit", "Max entries for history (default 20) or pending_completions (default 5).", minimum: 1, maximum: 200)
            .Build(),
        Group: ToolGroup.SubAgent);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        if (action is "spawn" or "send"
            && AmbientToolOutputStream.CurrentToolCallId is { Length: > 0 } toolCallId
            && ShouldShowCard(invocation, action))
        {
            return RunWithCardAsync(invocation, toolCallId, cancellationToken);
        }

        return action switch
        {
            "spawn" or "send" => _run.InvokeAsync(invocation, cancellationToken),
            "list" or "history" or "pending_completions" or "task_output" =>
                _inspect.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure(
                "Invalid action",
                "action must be one of: spawn, send, list, history, pending_completions, task_output."))
        };
    }

    private static bool ShouldShowCard(ToolInvocation invocation, string action)
    {
        if (string.Equals(action, "send", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        invocation.Arguments.TryGetString("message", out var message);
        return !string.IsNullOrWhiteSpace(message);
    }

    private async Task<ToolResult> RunWithCardAsync(
        ToolInvocation invocation,
        string toolCallId,
        CancellationToken cancellationToken)
    {
        invocation.Arguments.TryGetString("role", out var role);
        invocation.Arguments.TryGetString("message", out var message);
        invocation.Arguments.TryGetString("label", out var label);
        var parentSessionId = activeSessionContext.SessionId ?? string.Empty;
        var linked = runs.Link(toolCallId, cancellationToken);
        var session = cards.Open(
            toolCallId,
            parentSessionId,
            SubAgentCardText.TitleFrom(message, label, role),
            SubAgentCardText.RoleBadge(role, label));
        using (SubAgentCardAmbient.Push(session))
        {
            try
            {
                var result = await _run.InvokeAsync(invocation, linked).ConfigureAwait(false);
                if (!session.HandedOff)
                {
                    session.Seal(result.Succeeded ? SubAgentCardPhases.Succeeded : SubAgentCardPhases.Failed);
                }

                return result;
            }
            catch (OperationCanceledException) when (runs.IsStopRequested(toolCallId) && !cancellationToken.IsCancellationRequested)
            {
                if (!session.HandedOff)
                {
                    session.Seal(SubAgentCardPhases.Cancelled);
                }

                return ToolResult.Failure("Sub-agent stopped", "The user stopped this sub-agent.");
            }
            finally
            {
                if (!session.HandedOff)
                {
                    if (!session.IsSealed)
                    {
                        session.Seal(runs.IsStopRequested(toolCallId)
                            ? SubAgentCardPhases.Cancelled
                            : SubAgentCardPhases.Failed);
                    }

                    runs.Complete(toolCallId);
                    cards.Forget(toolCallId);
                }
            }
        }
    }
}
