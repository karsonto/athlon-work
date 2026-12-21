using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Infrastructure.History;

public sealed class HistoryListTranscriptsTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "history_list_transcripts",
        Description:
            "List archived conversation transcripts for this session. Each entry is a file name, write time, and message count. The compaction summary is an outline; use these files to recover original messages.",
        ToolSchema.Object().Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        var transcripts = await storage.ListSessionTranscriptsAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (transcripts.Count == 0)
        {
            return ToolResult.Success("No transcripts", "No archived transcripts for this session.");
        }

        var builder = new StringBuilder();
        foreach (var transcript in transcripts)
        {
            builder.Append(transcript.FileName)
                .Append(" written=")
                .Append(transcript.WrittenAt.ToString("O"))
                .Append(" messages=")
                .Append(transcript.MessageCount)
                .AppendLine();
        }

        return ToolResult.Success("Listed transcripts", builder.ToString().TrimEnd());
    }

    internal static bool TrySession(IActiveAgentSessionContext sessions, out string sessionId, out ToolResult error)
    {
        sessionId = sessions.SessionId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            error = null!;
            return true;
        }

        error = ToolResult.Failure("No session", "This tool requires an active agent session.");
        return false;
    }
}

public sealed class HistoryReadTranscriptTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "history_read_transcript",
        Description:
            "Read a character range from one archived transcript in this session. Pass the file name from history_list_transcripts unchanged. offset_chars is zero-based.",
        ToolSchema.Object()
            .String("file_name", "Transcript file name, for example transcript_1710000000.jsonl.", required: true, minLength: 1)
            .Integer("offset_chars", "Zero-based character offset.", minimum: 0)
            .Integer("limit_chars", "Maximum characters to return.", minimum: 1)
            .Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        if (!invocation.Arguments.TryGetString("file_name", out var fileName) || string.IsNullOrWhiteSpace(fileName))
        {
            return ToolResult.Failure("Missing file_name", "file_name is required.");
        }

        var offset = invocation.Arguments.GetInt32("offset_chars");
        var limit = invocation.Arguments.TryGetInt32("limit_chars", out var requested)
            ? requested
            : ContextTokenEstimator.EstimateCharacterBudget(SessionArchiveLimits.MaxToolOutputTokens);
        var text = await storage.ReadSessionTranscriptAsync(sessionId, fileName, offset, limit, cancellationToken)
            .ConfigureAwait(false);
        if (text is null)
        {
            return ToolResult.Failure("Transcript not found", "No transcript with that file name in this session.");
        }

        return ToolResult.Success("Read transcript", SessionArchiveLimits.Truncate(text));
    }
}

public sealed class HistorySearchTranscriptsTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "history_search_transcripts",
        Description:
            "Search archived transcripts in this session for a case-sensitive literal substring. Returns file name, character offset, and a short preview.",
        ToolSchema.Object()
            .String("query", "Case-sensitive literal substring.", required: true, minLength: 1)
            .Integer("limit", "Maximum matches.", minimum: 1, maximum: 20)
            .Integer("preview_chars", "Characters of preview around each match.", minimum: 40, maximum: 500)
            .Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        if (!invocation.Arguments.TryGetString("query", out var query) || string.IsNullOrEmpty(query))
        {
            return ToolResult.Failure("Missing query", "query is required.");
        }

        var limit = invocation.Arguments.GetInt32("limit", 8);
        var preview = invocation.Arguments.GetInt32("preview_chars", 240);
        var matches = await storage.SearchSessionTranscriptsAsync(sessionId, query, limit, preview, cancellationToken)
            .ConfigureAwait(false);
        if (matches.Count == 0)
        {
            return ToolResult.Success("No matches", "No archived transcript contains that text.");
        }

        var builder = new StringBuilder();
        foreach (var match in matches)
        {
            builder.Append(match.FileName)
                .Append(" offset=")
                .Append(match.Offset)
                .AppendLine();
            builder.AppendLine(match.Preview);
            builder.AppendLine("---");
        }

        return ToolResult.Success("Searched transcripts", SessionArchiveLimits.Truncate(builder.ToString().TrimEnd()));
    }
}

public sealed class HistoryReadEvictedTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "history_read_evicted",
        Description:
            "Read the full archived body of a tool result that was evicted from the active context. Pass the tool call id unchanged.",
        ToolSchema.Object()
            .String("tool_call_id", "Tool call id of the evicted result.", required: true, minLength: 1)
            .Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        if (!invocation.Arguments.TryGetString("tool_call_id", out var toolCallId) || !IsSafeToolCallId(toolCallId))
        {
            return ToolResult.Failure("Invalid tool_call_id", "tool_call_id must be a single path segment.");
        }

        var body = await storage.TryReadEvictedToolResultAsync(sessionId, toolCallId, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrEmpty(body))
        {
            return ToolResult.Failure("Not found", "No evicted tool result with that id in this session.");
        }

        return ToolResult.Success("Read evicted tool result", SessionArchiveLimits.Truncate(body));
    }

    internal static bool IsSafeToolCallId(string? toolCallId) =>
        !string.IsNullOrWhiteSpace(toolCallId)
        && toolCallId.Length <= 128
        && toolCallId.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0
        && !toolCallId.Contains("..", StringComparison.Ordinal);
}

public sealed class SessionNoteAppendTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool
{
    public ToolDefinition Definition => new(
        Name: "session_note_append",
        Description:
            "Append a short handoff note for this session's compaction handoff: the goal, confirmed decisions, failed paths, next step, and verification commands. The note is kept locally and reattached after compaction. Do not put preferences, names, or stable project facts here; those are extracted into memory after the turn and read with memory action=search.",
        ToolSchema.Object()
            .String("text", "Text appended exactly as provided.", required: true, minLength: 1)
            .Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        if (!invocation.Arguments.TryGetString("text", out var text) || string.IsNullOrWhiteSpace(text))
        {
            return ToolResult.Failure("Missing text", "text is required.");
        }

        var appended = await storage.TryAppendHandoffNoteAsync(sessionId, text, cancellationToken).ConfigureAwait(false);
        var usage = $"current: {appended.CurrentChars}\nmax: {appended.MaxChars}\nremaining: {appended.RemainingChars}";
        if (!appended.Written)
        {
            return ToolResult.Failure(
                "Note not written",
                "This append was rejected because it would exceed the limit. The existing note is unchanged.\n" + usage);
        }

        return ToolResult.Success("Appended handoff note", "Handoff note updated.\n" + usage);
    }
}

public sealed class SessionNoteReadTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "session_note_read",
        Description: "Read the current session handoff note.",
        ToolSchema.Object().Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        var note = await storage.ReadHandoffNoteAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(note))
        {
            return ToolResult.Success("No handoff note", "This session has no handoff note yet.");
        }

        return ToolResult.Success("Read handoff note", SessionArchiveLimits.Truncate(note));
    }
}

public sealed class RequestContextCompactTool(
    IContextCompactRequestStore compactRequests,
    IActiveAgentSessionContext sessions) : IAgentTool
{
    public ToolDefinition Definition => new(
        Name: "request_context_compact",
        Description:
            "Ask the runtime to compact this session on the next model round. Does not clear the workspace, environment, or session. Call session_note_append first. Use only when the current phase can close and the token budget is getting tight.",
        ToolSchema.Object().Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return Task.FromResult(error);
        }

        compactRequests.Request(sessionId);
        return Task.FromResult(ToolResult.Success(
            "Compaction requested",
            "The next model round will compact this session without clearing the environment."));
    }
}

public sealed class HistorySurfaceRecordsTool(
    ICompactionSurfaceStore surfaceStore,
    IActiveAgentSessionContext sessions) : IAgentTool, IParallelizableAgentTool
{
    public ToolDefinition Definition => new(
        Name: "history_surface_records",
        Description:
            "List this session's recorded compaction checkpoints: which message ids each summary replaced, "
            + "what was kept verbatim, and how many tokens it saved. Use it to tell whether earlier detail was "
            + "compacted away, then history_search_transcripts / history_read_transcript to recover it.",
        ToolSchema.Object().Build());

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!HistoryListTranscriptsTool.TrySession(sessions, out var sessionId, out var error))
        {
            return error;
        }

        var records = await surfaceStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (records.Count == 0)
        {
            return ToolResult.Success(
                "No compaction records",
                "This session has no recorded compaction checkpoints.");
        }

        var builder = new StringBuilder();
        foreach (var record in records)
        {
            builder.Append(record.RecordedAt.ToString("O"))
                .Append(" compaction=").Append(record.CompactionId)
                .Append(" summary=").Append(record.SummaryMessageId)
                .Append(" strategy=").Append(record.Strategy ?? "-")
                .Append(" trigger=").Append(record.Trigger ?? "-")
                .Append(" tokens=").Append(record.TokensBefore)
                .Append("->").Append(record.TokensAfter)
                .Append(" saved=").Append(record.SavedTokens)
                .Append(" shadowed=").Append(record.ShadowedMessageIds.Count)
                .Append(" retained=").Append(record.RetainedMessageIds.Count)
                .AppendLine();
            if (record.ShadowedMessageIds.Count > 0)
            {
                builder.Append("  shadowed ids: ")
                    .Append(string.Join(", ", record.ShadowedMessageIds))
                    .AppendLine();
            }
        }

        return ToolResult.Success("Listed compaction records", builder.ToString().TrimEnd());
    }
}

public sealed class SessionHistoryTool(
    IFileStorageService storage,
    IActiveAgentSessionContext sessions,
    ICompactionSurfaceStore? surfaceStore = null) : IAgentTool, IParallelizableAgentTool
{
    private readonly HistoryListTranscriptsTool _list = new(storage, sessions);
    private readonly HistoryReadTranscriptTool _read = new(storage, sessions);
    private readonly HistorySearchTranscriptsTool _search = new(storage, sessions);
    private readonly HistoryReadEvictedTool _readEvicted = new(storage, sessions);
    private readonly HistorySurfaceRecordsTool? _surface =
        surfaceStore is null ? null : new HistorySurfaceRecordsTool(surfaceStore, sessions);

    public ToolDefinition Definition => new(
        Name: "session_history",
        Description:
            "Inspect archived conversation transcripts and evicted tool results for this session. "
            + "action=list: list archived transcripts; "
            + "action=read: read a character range from one transcript (requires file_name, optional offset_chars/limit_chars); "
            + "action=search: case-sensitive literal search across archived transcripts (requires query, optional limit/preview_chars); "
            + "action=read_evicted: read full body of an evicted tool result (requires tool_call_id); "
            + "action=surface_records: list recorded compaction checkpoints (which message ids each summary replaced).",
        ToolSchema.Object()
            .String("action", "History operation to perform.", required: true, enumValues: ["list", "read", "search", "read_evicted", "surface_records"])
            .String("file_name", "Transcript file name for action=read (from action=list).", minLength: 1)
            .Integer("offset_chars", "Zero-based character offset for action=read.", minimum: 0)
            .Integer("limit_chars", "Maximum characters to return for action=read.", minimum: 1)
            .String("query", "Case-sensitive literal substring for action=search.", minLength: 1)
            .Integer("limit", "Maximum matches for action=search (default 8).", minimum: 1, maximum: 20)
            .Integer("preview_chars", "Preview characters around each match for action=search (default 240).", minimum: 40, maximum: 500)
            .String("tool_call_id", "Tool call id of the evicted result for action=read_evicted.", minLength: 1)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "list" => _list.InvokeAsync(invocation, cancellationToken),
            "read" => _read.InvokeAsync(invocation, cancellationToken),
            "search" => _search.InvokeAsync(invocation, cancellationToken),
            "read_evicted" => _readEvicted.InvokeAsync(invocation, cancellationToken),
            "surface_records" => _surface is null
                ? Task.FromResult(ToolResult.Failure(
                    "Unavailable",
                    "Compaction surface records are not available in this runtime."))
                : _surface.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure(
                "Invalid action",
                "action must be one of: list, read, search, read_evicted, surface_records."))
        };
    }
}

public sealed class SessionContextTool(
    IFileStorageService storage,
    IContextCompactRequestStore compactRequests,
    IActiveAgentSessionContext sessions) : IAgentTool
{
    private readonly SessionNoteReadTool _readNote = new(storage, sessions);
    private readonly SessionNoteAppendTool _appendNote = new(storage, sessions);
    private readonly RequestContextCompactTool _compact = new(compactRequests, sessions);

    public ToolDefinition Definition => new(
        Name: "session_context",
        Description:
            "Manage this session's compaction handoff note and context compaction. "
            + "action=read_note: read the current session handoff note; "
            + "action=append_note: append a short handoff note (goal, decisions, failed paths, next step; requires text); "
            + "action=compact: ask the runtime to compact this session on the next model round (call append_note first).",
        ToolSchema.Object()
            .String("action", "Session context operation to perform.", required: true, enumValues: ["read_note", "append_note", "compact"])
            .String("text", "Text appended verbatim for action=append_note.", minLength: 1)
            .Build());

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var action = invocation.Arguments.GetString("action")?.Trim();
        return action switch
        {
            "read_note" => _readNote.InvokeAsync(invocation, cancellationToken),
            "append_note" => _appendNote.InvokeAsync(invocation, cancellationToken),
            "compact" => _compact.InvokeAsync(invocation, cancellationToken),
            _ => Task.FromResult(ToolResult.Failure("Invalid action", "action must be one of: read_note, append_note, compact."))
        };
    }
}
