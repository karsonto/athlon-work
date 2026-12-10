using Athlon.Agent.Core;
using Athlon.Agent.Core.Memory;

namespace Athlon.Agent.Infrastructure.Memory;

/// <summary>Merged session memory + account profile reads.</summary>
public sealed class MemoryTool(
    ILongTermMemory longTermMemory,
    IProfileMemory profileMemory,
    AppSettings settings) : IAgentTool, ILongTermMemoryTool, IParallelizableAgentTool
{
    private readonly MemorySearchTool _search = new(longTermMemory);
    private readonly MemoryGetTool _get = new(longTermMemory);
    private readonly ProfileGetTool _profile = new(profileMemory, settings);

    public ToolDefinition Definition => new(
        Name: "memory",
        Description:
            "Read durable memory and the account-level habit profile. "
            + "action=search: keyword search in session MEMORY.md / daily files (requires query); "
            + "action=get: read line range from a memory file after search (requires path, start_line, end_line); "
            + "action=profile: read account habits/lessons (optional file=user|lessons; omit file to list). "
            + "Session handoff notes are not memory — use session action=read_note / append_note.",
        ToolSchema.Object()
            .String("action", "Memory operation to perform.", required: true, enumValues: ["search", "get", "profile"])
            .String("query", "Keywords for action=search.", minLength: 1)
            .String("path", "Relative memory path for action=get (e.g. MEMORY.md or 2026-04-01.md).", minLength: 1)
            .Integer("start_line", "1-based start line for action=get.", minimum: 1)
            .Integer("end_line", "1-based end line for action=get.", minimum: 1)
            .String("file", "Profile document for action=profile.", enumValues: ["user", "lessons"])
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "search" => _search.InvokeAsync(invocation, cancellationToken),
            "get" => _get.InvokeAsync(invocation, cancellationToken),
            "profile" => _profile.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: search, get, profile."))
        };
    }
}
