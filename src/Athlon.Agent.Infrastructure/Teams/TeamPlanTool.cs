using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.Teams;

namespace Athlon.Agent.Infrastructure.Teams;

/// <summary>
/// Creates a whole subtask DAG in one Leader call. Plan-local keys let entries depend on each other;
/// dependents auto-start when their dependencies succeed.
/// </summary>
public sealed class TeamPlanTool(
    AppSettings settings,
    ITeamTaskStore taskStore,
    ITeamDefinitionStore teamStore,
    IAgentProfileStore profileStore,
    ITeamTraceStore traceStore) : IAgentTool, ITeamLeaderTool, IExcludedFromChildAgentToolkit
{
    private const int MaxPlanEntries = 20;

    public ToolDefinition Definition => new(
        "team_plan",
        "Create several linked subtasks in one call (a dependency graph). Each entry has a plan-local key; "
        + "depends_on may list keys from this plan or existing subtask ids. Entries with depends_on start "
        + "automatically when their dependencies succeed (auto_dispatch, default true). With dispatch=true (default) "
        + "entries without dependencies are queued immediately — then STOP and let the outer loop run them.",
        ToolSchema.Object()
            .Array(
                "subtasks",
                "Plan entries",
                required: true,
                items: ToolSchema.Object()
                    .String("key", "Plan-local key, e.g. api / ui / verify", required: true, minLength: 1)
                    .String("assignee_profile_id", "Worker profile id", required: true, minLength: 1)
                    .String("title", "Short title", required: true, minLength: 1)
                    .String("handoff", "Goal and instructions for the Worker", required: true, minLength: 1)
                    .String("acceptance_criteria", "What done means", required: true, minLength: 1)
                    .String("facts", "Optional known facts")
                    .String("constraints", "Optional hard constraints")
                    .String("artifacts", "Optional comma-separated artifact refs")
                    .String("depends_on", "Optional comma-separated plan keys or existing subtask ids")
                    .String("write_scope", "Optional comma-separated workspace-relative paths/globs this entry modifies")
                    .Boolean("auto_dispatch", "Start automatically once depends_on succeed (default true)")
                    .Build(),
                minItems: 1,
                maxItems: MaxPlanEntries)
            .Boolean("dispatch", "Queue entries without dependencies immediately (default true)", defaultValue: true)
            .Build(),
        Group: ToolGroup.Builtin);

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!settings.Teams.Enabled)
        {
            return ToolResult.Failure("Teams disabled", "Teams feature is disabled.");
        }

        if (!TeamToolHelpers.TryGetTask(out var scoped, out var gateError))
        {
            return gateError!;
        }

        if (!invocation.Arguments.TryGetArray("subtasks", out var array) || array.GetArrayLength() == 0)
        {
            return ToolResult.Failure("Invalid args", "subtasks must be a non-empty array.");
        }

        if (array.GetArrayLength() > MaxPlanEntries)
        {
            return ToolResult.Failure("Invalid args", $"At most {MaxPlanEntries} entries per team_plan call.");
        }

        var dispatch = invocation.Arguments.GetBoolean("dispatch", true);
        var entries = new List<PlanEntry>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return ToolResult.Failure("Invalid args", "Each subtasks entry must be an object.");
            }

            var entry = new PlanEntry(
                Key: Str(item, "key"),
                Assignee: Str(item, "assignee_profile_id"),
                Title: Str(item, "title"),
                Handoff: Str(item, "handoff"),
                Acceptance: Str(item, "acceptance_criteria"),
                Facts: Str(item, "facts"),
                Constraints: Str(item, "constraints"),
                Artifacts: Str(item, "artifacts"),
                DependsOn: TeamToolHelpers.ParseArtifactRefs(Str(item, "depends_on")),
                WriteScope: TeamWorkerHelpers.ParseWriteScope(Str(item, "write_scope")),
                AutoDispatch: !item.TryGetProperty("auto_dispatch", out var auto)
                              || auto.ValueKind != JsonValueKind.False);
            var missing = new[]
                {
                    ("key", entry.Key), ("assignee_profile_id", entry.Assignee), ("title", entry.Title),
                    ("handoff", entry.Handoff), ("acceptance_criteria", entry.Acceptance)
                }
                .Where(f => string.IsNullOrWhiteSpace(f.Item2))
                .Select(f => f.Item1)
                .ToList();
            if (missing.Count > 0)
            {
                return ToolResult.Failure(
                    "Invalid args",
                    $"Plan entry '{(string.IsNullOrWhiteSpace(entry.Key) ? "?" : entry.Key)}' is missing: {string.Join(", ", missing)}.");
            }

            entries.Add(entry);
        }

        var duplicate = entries.GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return ToolResult.Failure("Invalid args", $"Duplicate plan key '{duplicate.Key}'.");
        }

        var team = await teamStore.GetAsync(scoped.TeamId, cancellationToken).ConfigureAwait(false);
        if (team is null)
        {
            return ToolResult.Failure("Team missing", $"Team '{scoped.TeamId}' not found.");
        }

        var profileIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assignee in entries.Select(e => e.Assignee).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var profile = await profileStore.GetAsync(assignee, cancellationToken).ConfigureAwait(false);
            if (profile is null)
            {
                return ToolResult.Failure("Unknown profile", $"Profile '{assignee}' not found.");
            }

            if (!team.WorkerProfileIds.Contains(profile.Id, StringComparer.OrdinalIgnoreCase))
            {
                return ToolResult.Failure(
                    "Not a worker",
                    $"Profile '{profile.Name}' is not a Worker on team '{team.Name}'.");
            }

            profileIds[assignee] = profile.Id;
        }

        if (FindPlanCycle(entries) is { } cycleKey)
        {
            return ToolResult.Failure("Dependency cycle", $"depends_on forms a cycle through plan key '{cycleKey}'.");
        }

        var created = new List<(PlanEntry Entry, TeamSubTask Sub)>();
        var (task, error) = await TeamToolHelpers.MutateLockedAsync(
            taskStore,
            live =>
            {
                var keyToId = entries.ToDictionary(
                    e => e.Key,
                    _ => "sub_" + IdGen.NewId()[..8],
                    StringComparer.OrdinalIgnoreCase);
                var existing = live.SubTasks.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                {
                    var unknown = entry.DependsOn
                        .Where(d => !keyToId.ContainsKey(d) && !existing.Contains(d))
                        .ToList();
                    if (unknown.Count > 0)
                    {
                        return ToolResult.Failure(
                            "Invalid depends_on",
                            $"Plan entry '{entry.Key}' depends on unknown key/id(s): {string.Join(", ", unknown)}.");
                    }
                }

                var isNextWave = live.SubTasks.Any(s =>
                    s.Status is TeamSubTaskStatus.Succeeded or TeamSubTaskStatus.Failed);
                var maxRepair = Math.Max(1, settings.Teams.MaxRepairRounds);
                if (isNextWave && live.RepairRoundsUsed >= maxRepair)
                {
                    return ToolResult.Failure(
                        "Max scheduling rounds",
                        $"Team reached MaxRepairRounds={maxRepair}. Ask the user or submit partial/failed.");
                }

                foreach (var entry in entries)
                {
                    var depends = entry.DependsOn
                        .Select(d => keyToId.TryGetValue(d, out var id) ? id : d)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
#pragma warning disable CS0618
                    var sub = new TeamSubTask
                    {
                        Id = keyToId[entry.Key],
                        Title = entry.Title,
                        AssigneeProfileId = profileIds[entry.Assignee],
                        DependsOn = depends,
                        Handoff = entry.Handoff,
                        Facts = entry.Facts,
                        Constraints = entry.Constraints,
                        AcceptanceCriteria = entry.Acceptance,
                        ArtifactRefs = TeamToolHelpers.ParseArtifactRefs(entry.Artifacts),
                        WriteScope = entry.WriteScope,
                        AutoDispatch = entry.AutoDispatch,
                        Status = depends.Count == 0 ? TeamSubTaskStatus.Ready : TeamSubTaskStatus.Pending,
                        Iteration = 1,
                        MaxIterations = maxRepair
                    };
#pragma warning restore CS0618
                    live.SubTasks.Add(sub);
                    created.Add((entry, sub));
                }

                if (isNextWave)
                {
                    live.RepairRoundsUsed += 1;
                }

                TeamWorkerHelpers.RefreshReady(live);
                if (dispatch)
                {
                    foreach (var (_, sub) in created.Where(c => c.Sub.Status == TeamSubTaskStatus.Ready))
                    {
                        sub.MemberSessionId ??= TeamWorkerHelpers.NewMemberSessionId();
                        sub.Status = TeamSubTaskStatus.Queued;
                    }
                }

                return null;
            },
            cancellationToken).ConfigureAwait(false);

        if (error is not null)
        {
            return error;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Created {created.Count} subtask(s):");
        foreach (var (entry, sub) in created)
        {
            sb.AppendLine(
                $"- {entry.Key} → {sub.Id} [{sub.Status}] {sub.Title}"
                + (sub.DependsOn.Count > 0 ? $" depends_on={string.Join(",", sub.DependsOn)}" : "")
                + (sub.WriteScope.Count > 0 ? $" write_scope={string.Join(",", sub.WriteScope)}" : ""));
            await traceStore.AppendAsync(
                task!.RootSessionId,
                task.TaskId,
                new TeamTraceEvent
                {
                    Type = "subtask.created",
                    NodeId = sub.Id,
                    ProfileId = sub.AssigneeProfileId,
                    SubTaskId = sub.Id,
                    Message = sub.Title
                },
                cancellationToken).ConfigureAwait(false);
            if (sub.Status == TeamSubTaskStatus.Queued)
            {
                await traceStore.AppendAsync(
                    task.RootSessionId,
                    task.TaskId,
                    new TeamTraceEvent
                    {
                        Type = "worker.queued",
                        NodeId = sub.Id,
                        FromNodeId = "leader",
                        ToNodeId = sub.Id,
                        ProfileId = sub.AssigneeProfileId,
                        SubTaskId = sub.Id,
                        Iteration = sub.Iteration,
                        Message = "queued by team_plan"
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }

        sb.AppendLine(dispatch
            ? "Entries without dependencies are queued; dependents start automatically. End your turn now."
            : "Nothing dispatched yet — call team_dispatch for the Ready entries, then end your turn.");
        return ToolResult.Success("plan created", sb.ToString());
    }

    private static string Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? ""
            : "";

    private static string? FindPlanCycle(IReadOnlyList<PlanEntry> entries)
    {
        var edges = entries.ToDictionary(
            e => e.Key,
            e => e.DependsOn,
            StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        string? Visit(string key)
        {
            if (state.TryGetValue(key, out var s))
            {
                return s == 1 ? key : null;
            }

            state[key] = 1;
            foreach (var dep in edges[key].Where(edges.ContainsKey))
            {
                if (Visit(dep) is { } hit)
                {
                    return hit;
                }
            }

            state[key] = 2;
            return null;
        }

        return entries.Select(e => Visit(e.Key)).FirstOrDefault(hit => hit is not null);
    }

    private sealed record PlanEntry(
        string Key,
        string Assignee,
        string Title,
        string Handoff,
        string Acceptance,
        string Facts,
        string Constraints,
        string Artifacts,
        List<string> DependsOn,
        List<string> WriteScope,
        bool AutoDispatch);
}
