using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Infrastructure.History;

/// <summary>Merged session transcript history + handoff note / compaction controls.</summary>
public sealed class SessionTool(
    IFileStorageService storage,
    IContextCompactRequestStore compactRequests,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    private readonly SessionHistoryTool _history = new(storage, sessions);
    private readonly SessionContextTool _context = new(storage, compactRequests, sessions);

    public ToolDefinition Definition => new(
        Name: "session",
        Description:
            "Inspect this session's archived transcripts / evicted tool results, and manage the compaction handoff note. "
            + "action=list|read|search|read_evicted: transcript / eviction ops (see parameters); "
            + "action=read_note|append_note|compact: handoff note and compaction request "
            + "(append_note requires text; call append_note before compact).",
        ToolSchema.Object()
            .String(
                "action",
                "Session operation to perform.",
                required: true,
                enumValues:
                [
                    "list",
                    "read",
                    "search",
                    "read_evicted",
                    "read_note",
                    "append_note",
                    "compact"
                ])
            .String("file_name", "Transcript file name for action=read (from action=list).", minLength: 1)
            .Integer("offset_chars", "Zero-based character offset for action=read.", minimum: 0)
            .Integer("limit_chars", "Maximum characters to return for action=read.", minimum: 1)
            .String("query", "Case-sensitive literal substring for action=search.", minLength: 1)
            .Integer("limit", "Maximum matches for action=search (default 8).", minimum: 1, maximum: 20)
            .Integer("preview_chars", "Preview characters around each match for action=search (default 240).", minimum: 40, maximum: 500)
            .String("tool_call_id", "Tool call id of the evicted result for action=read_evicted.", minLength: 1)
            .String("text", "Text appended verbatim for action=append_note.", minLength: 1)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "list" or "read" or "search" or "read_evicted" => _history.InvokeAsync(invocation, cancellationToken),
            "read_note" or "append_note" or "compact" => _context.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure(
                "Invalid action",
                "action must be one of: list, read, search, read_evicted, read_note, append_note, compact."))
        };
    }
}
