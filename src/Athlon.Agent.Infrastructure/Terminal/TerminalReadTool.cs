using Athlon.Agent.Core;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.Infrastructure.Terminal;

/// <summary>Merged read-only terminal queries: output ring buffer + session metadata.</summary>
public sealed class TerminalReadTool(ITerminalAutomationHost host) : IAgentTool, ITerminalTool
{
    private readonly TerminalReadOutputTool _output = new(host);
    private readonly TerminalGetSessionInfoTool _info = new(host);

    public ToolDefinition Definition { get; } = new(
        "terminal_read",
        "Read-only queries for the open workspace Terminal tab. "
            + "action=output: read recent ConPTY ring-buffer text (optional max_chars, default 8000); "
            + "action=info: get title, cwd, attachment, and process_alive.",
        ToolSchema.Object()
            .String("action", "Terminal read action.", required: true, enumValues: ["output", "info"])
            .Integer(
                "max_chars",
                "Maximum characters for action=output (default 8000).",
                required: false,
                minimum: 256,
                maximum: 64000)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "output" => _output.InvokeAsync(invocation, cancellationToken),
            "info" => _info.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: output, info."))
        };
    }
}
