using System.Collections.Concurrent;
using System.Text;
using Athlon.Agent.Core.Streaming;

namespace Athlon.Agent.Core.SubAgents;

public static class SubAgentCardPhases
{
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

public static class SubAgentActivityVerbs
{
    public const string Searching = "searching";
    public const string Reading = "reading";
    public const string Exploring = "exploring";
    public const string Running = "running";
    public const string Writing = "writing";
}

/// <summary>Snapshot pushed to the chat timeline while a sub-agent run is in flight.</summary>
public sealed record SubAgentCardUpdate(
    string ToolCallId,
    string ParentSessionId,
    string Title,
    string Role,
    string? ActivityVerb,
    string? ActivityDetail,
    int ExploredFileCount,
    string Phase);

public interface ISubAgentCardSink
{
    void Publish(SubAgentCardUpdate update);
}

public sealed class NullSubAgentCardSink : ISubAgentCardSink
{
    public static readonly NullSubAgentCardSink Instance = new();

    public void Publish(SubAgentCardUpdate update)
    {
    }
}

/// <summary>
/// Cancels one sub-agent run without cancelling the parent turn.
/// <see cref="Link"/> returns a token that fires when the user stops that card or the parent token fires.
/// </summary>
public interface ISubAgentRunControl
{
    CancellationToken Link(string toolCallId, CancellationToken parentToken);

    bool TryGetToken(string toolCallId, out CancellationToken token);

    bool TryCancel(string toolCallId);

    bool IsStopRequested(string toolCallId);

    void Complete(string toolCallId);
}

public static class SubAgentCardText
{
    public static bool ShouldDisplayCard(string? toolName, string? argumentsText)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return false;
        }

        var action = Argument(argumentsText, "action");
        var hasMessage = !string.IsNullOrWhiteSpace(Argument(argumentsText, "message"));
        if (string.Equals(toolName, "sessions_send", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(toolName, "sessions_spawn", StringComparison.OrdinalIgnoreCase))
        {
            return hasMessage;
        }

        if (!string.Equals(toolName, "subagent", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(toolName, "subagent_run", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (action is "list" or "history" or "pending_completions" or "task_output")
        {
            return false;
        }

        if (string.Equals(action, "send", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // spawn, or args that already include the task message while action is still streaming in.
        return (action is null or "spawn") && hasMessage;
    }

    public static string TitleFrom(string? message, string? label, string? role)
    {
        var fromMessage = OneLine(message);
        if (fromMessage.Length > 0)
        {
            return Truncate(fromMessage, 72);
        }

        var fromLabel = OneLine(label);
        if (fromLabel.Length > 0)
        {
            return Truncate(fromLabel, 72);
        }

        var fromRole = OneLine(role);
        return fromRole.Length > 0 ? Truncate(fromRole, 72) : "Subagent";
    }

    public static string RoleBadge(string? role, string? label)
    {
        var line = OneLine(role);
        if (line.Length == 0)
        {
            line = OneLine(label);
        }

        if (line.Length == 0)
        {
            return "Subagent";
        }

        var colon = line.IndexOf(':');
        if (colon is > 0 and <= 24)
        {
            line = line[..colon].Trim();
        }

        return Truncate(line, 28);
    }

    public static SubAgentCardUpdate Describe(
        string toolCallId,
        string parentSessionId,
        string? toolName,
        string? argumentsText,
        string phase) =>
        new(
            toolCallId,
            parentSessionId,
            TitleFrom(
                Argument(argumentsText, "message"),
                Argument(argumentsText, "label"),
                Argument(argumentsText, "role")),
            RoleBadge(Argument(argumentsText, "role"), Argument(argumentsText, "label")),
            null,
            null,
            0,
            phase);

    public static string? Argument(string? argumentsText, string name)
    {
        if (string.IsNullOrWhiteSpace(argumentsText) || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (ToolCallStreamingJsonHelper.TryExtractStringProperty(argumentsText, name, out var jsonValue)
            && !string.IsNullOrWhiteSpace(jsonValue))
        {
            return jsonValue;
        }

        foreach (var line in argumentsText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            var separator = trimmed.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = trimmed[..separator].Trim();
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = trimmed[(separator + 1)..].Trim().Trim('"');
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    private static string OneLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Join(
            ' ',
            value.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split(['\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Truncate(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        return value[..(max - 1)] + "…";
    }
}

/// <summary>Live child-tool activity for one parent <c>subagent</c> tool call.</summary>
public sealed class SubAgentCardSession
{
    private readonly ISubAgentCardSink _sink;
    private readonly ISubAgentRunControl _runs;
    private readonly object _gate = new();
    private readonly Dictionary<string, ChildTool> _children = new(StringComparer.Ordinal);
    private readonly HashSet<string> _explored = new(StringComparer.OrdinalIgnoreCase);
    private string? _activityVerb;
    private string? _activityDetail;
    private string _phase = SubAgentCardPhases.Running;
    private bool _sealed;

    public SubAgentCardSession(
        ISubAgentCardSink sink,
        ISubAgentRunControl runs,
        string toolCallId,
        string parentSessionId,
        string title,
        string role)
    {
        _sink = sink;
        _runs = runs;
        ToolCallId = toolCallId;
        ParentSessionId = parentSessionId;
        Title = title;
        Role = role;
    }

    public string ToolCallId { get; }

    public string ParentSessionId { get; }

    public string Title { get; }

    public string Role { get; }

    public bool HandedOff { get; private set; }

    public bool IsSealed => _sealed;

    public void HandOff() => HandedOff = true;

    public void Publish()
    {
        if (TrySnapshot(out var update))
        {
            _sink.Publish(update);
        }
    }

    public void Seal(string phase)
    {
        SubAgentCardUpdate update;
        lock (_gate)
        {
            if (_sealed)
            {
                return;
            }

            _sealed = true;
            _phase = string.IsNullOrWhiteSpace(phase) ? SubAgentCardPhases.Failed : phase;
            update = Snapshot();
        }

        _sink.Publish(update);
    }

    public void Observe(AgentStreamEvent streamEvent)
    {
        if (_sealed || _runs.IsStopRequested(ToolCallId))
        {
            return;
        }

        var publish = false;
        lock (_gate)
        {
            if (_sealed)
            {
                return;
            }

            switch (streamEvent)
            {
                case AgentStreamEvent.ToolCallStart(var id, var toolName, _):
                    var started = new ChildTool(toolName);
                    _children[id] = started;
                    publish = Apply(started);
                    break;
                case AgentStreamEvent.ToolCallArgs(var id, var delta):
                    if (_children.TryGetValue(id, out var existing) && !string.IsNullOrEmpty(delta))
                    {
                        if (existing.Args.Length < 8192)
                        {
                            existing.Args.Append(delta);
                        }

                        publish = Apply(existing);
                    }

                    break;
                case AgentStreamEvent.ToolCallEnd(var endId):
                    publish = Finish(endId);
                    break;
                case AgentStreamEvent.ToolCallResult(var resultId, _, _, _):
                    publish = Finish(resultId);
                    break;
            }
        }

        bool Finish(string? callId)
        {
            if (string.IsNullOrEmpty(callId) || !_children.Remove(callId, out var finished))
            {
                return false;
            }

            return Apply(finished);
        }

        if (publish)
        {
            Publish();
        }
    }

    private bool Apply(ChildTool child)
    {
        var args = child.Args.ToString();
        var (verb, detail) = Describe(child.Name, args);
        var exploredChanged = NoteExplored(child.Name, args);
        var changed = exploredChanged
            || !string.Equals(verb, _activityVerb, StringComparison.Ordinal)
            || !string.Equals(detail, _activityDetail, StringComparison.Ordinal);
        _activityVerb = verb;
        _activityDetail = detail;
        return changed;
    }

    private bool NoteExplored(string? toolName, string args)
    {
        if (toolName is not ("file_read" or "glob_files" or "file_list"))
        {
            return false;
        }

        var path = SubAgentCardText.Argument(args, "path")
            ?? (toolName == "file_read" ? null : SubAgentCardText.Argument(args, "pattern"));
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return _explored.Add(path.Trim());
    }

    private static (string? Verb, string? Detail) Describe(string? toolName, string args)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return (null, null);
        }

        var path = SubAgentCardText.Argument(args, "path");
        var pattern = SubAgentCardText.Argument(args, "pattern");
        var description = SubAgentCardText.Argument(args, "description");
        var command = SubAgentCardText.Argument(args, "command");
        return toolName switch
        {
            "file_read" => (SubAgentActivityVerbs.Reading, TrimDetail(path)),
            "grep_files" => (SubAgentActivityVerbs.Searching, TrimDetail(description ?? pattern)),
            "glob_files" or "file_list" => (SubAgentActivityVerbs.Exploring, TrimDetail(description ?? pattern ?? path)),
            "execute_command" => (SubAgentActivityVerbs.Running, TrimDetail(description ?? command)),
            "file_write" or "file_edit" or "apply_patch" => (SubAgentActivityVerbs.Writing, TrimDetail(path)),
            _ => (SubAgentActivityVerbs.Running, TrimDetail(toolName))
        };
    }

    private static string? TrimDetail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var flat = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 80 ? flat : flat[..79] + "…";
    }

    private bool TrySnapshot(out SubAgentCardUpdate update)
    {
        lock (_gate)
        {
            if (_sealed)
            {
                update = Snapshot();
                return false;
            }

            update = Snapshot();
            return true;
        }
    }

    private SubAgentCardUpdate Snapshot() =>
        new(
            ToolCallId,
            ParentSessionId,
            Title,
            Role,
            _activityVerb,
            _activityDetail,
            _explored.Count,
            _phase);

    private sealed class ChildTool(string name)
    {
        public string Name { get; } = name;

        public StringBuilder Args { get; } = new();
    }
}

public static class SubAgentCardAmbient
{
    private static readonly AsyncLocal<SubAgentCardSession?> Slot = new();

    public static SubAgentCardSession? Current => Slot.Value;

    public static IDisposable Push(SubAgentCardSession session)
    {
        var previous = Slot.Value;
        Slot.Value = session;
        return new Pop(previous);
    }

    private sealed class Pop(SubAgentCardSession? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}

public sealed class SubAgentCardRegistry(ISubAgentCardSink sink, ISubAgentRunControl runs)
{
    private readonly ConcurrentDictionary<string, SubAgentCardSession> _sessions = new(StringComparer.Ordinal);

    public SubAgentCardSession Open(string toolCallId, string parentSessionId, string title, string role)
    {
        var session = new SubAgentCardSession(sink, runs, toolCallId, parentSessionId, title, role);
        _sessions[toolCallId] = session;
        session.Publish();
        return session;
    }

    public SubAgentCardSession? Find(string? toolCallId) =>
        toolCallId is not null && _sessions.TryGetValue(toolCallId, out var session) ? session : null;

    public void Forget(string toolCallId) => _sessions.TryRemove(toolCallId, out _);
}
