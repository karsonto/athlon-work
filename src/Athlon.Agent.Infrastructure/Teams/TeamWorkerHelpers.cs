using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Teams;

namespace Athlon.Agent.Infrastructure.Teams;

internal static class TeamWorkerHelpers
{
    /// <summary>Error prefix on Pending subtasks whose dependency is Failed/Cancelled (recoverable).</summary>
    public const string BlockedByDependencyPrefix = "blocked: dependency ";

    /// <summary>Error written by older builds that cascade-cancelled dependents; such rows are revivable.</summary>
    public const string LegacyCascadeCancelError = "dependency failed or cancelled";

    private const int UpstreamTotalChars = 6000;
    private const int UpstreamMinCharsPerDependency = 600;

    public static string NewMemberSessionId() => "mbr_" + IdGen.NewId()[..10];

    /// <summary>
    /// Promotes Pending subtasks whose dependencies all succeeded to Ready (or Queued when
    /// <see cref="TeamSubTask.AutoDispatch"/>). A Failed/Cancelled dependency only marks the row as
    /// blocked so a later redispatch of that dependency can still unblock it.
    /// </summary>
    public static IReadOnlyList<TeamSubTask> RefreshReady(TeamTask task)
    {
        var succeeded = task.SubTasks
            .Where(s => s.Status is TeamSubTaskStatus.Succeeded)
            .Select(s => s.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var failedOrCancelled = task.SubTasks
            .Where(s => s.Status is TeamSubTaskStatus.Failed or TeamSubTaskStatus.Cancelled)
            .Select(s => s.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var autoQueued = new List<TeamSubTask>();
        foreach (var sub in task.SubTasks.Where(s => s.Status == TeamSubTaskStatus.Pending).ToList())
        {
            var blockers = sub.DependsOn.Where(d => failedOrCancelled.Contains(d)).ToList();
            if (blockers.Count > 0)
            {
                sub.Error = BlockedByDependencyPrefix + string.Join(", ", blockers) + " failed or cancelled";
                continue;
            }

            if (IsBlockedMarker(sub.Error))
            {
                sub.Error = null;
            }

            if (sub.DependsOn.Count == 0 || sub.DependsOn.All(d => succeeded.Contains(d)))
            {
                if (sub.AutoDispatch && sub.DependsOn.Count > 0)
                {
                    sub.Status = TeamSubTaskStatus.Queued;
                    sub.MemberSessionId ??= NewMemberSessionId();
                    sub.StartedAt = null;
                    sub.CompletedAt = null;
                    autoQueued.Add(sub);
                }
                else
                {
                    sub.Status = TeamSubTaskStatus.Ready;
                }
            }
        }

        return autoQueued;
    }

    public static bool IsBlockedMarker(string? error) =>
        error?.StartsWith(BlockedByDependencyPrefix, StringComparison.Ordinal) == true;

    public static bool IsBlockedPending(TeamSubTask sub) =>
        sub.Status == TeamSubTaskStatus.Pending && IsBlockedMarker(sub.Error);

    /// <summary>
    /// When nothing is Ready/Queued/Running, remaining Pending subtasks can never start
    /// (their dependency chain ends in a Failed/Cancelled row). Cancel them so submit/finalize can proceed.
    /// </summary>
    public static IReadOnlyList<TeamSubTask> CancelUnreachablePending(TeamTask task, string reason)
    {
        if (task.SubTasks.Any(s => s.Status is TeamSubTaskStatus.Ready
                or TeamSubTaskStatus.Queued
                or TeamSubTaskStatus.Running
                or TeamSubTaskStatus.WaitingRedispatch))
        {
            return [];
        }

        var cancelled = new List<TeamSubTask>();
        foreach (var sub in task.SubTasks.Where(s => s.Status == TeamSubTaskStatus.Pending))
        {
            sub.Status = TeamSubTaskStatus.Cancelled;
            sub.Error = reason;
            sub.CompletedAt = DateTimeOffset.UtcNow;
            cancelled.Add(sub);
        }

        return cancelled;
    }

    /// <summary>
    /// Re-opens dependents of <paramref name="subTaskId"/> that were cascade-cancelled by older builds,
    /// so redispatching a failed dependency restores the planned downstream work.
    /// </summary>
    public static IReadOnlyList<TeamSubTask> ReviveCascadeCancelledDependents(TeamTask task, string subTaskId)
    {
        var revived = new List<TeamSubTask>();
        var frontier = new Queue<string>([subTaskId]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { subTaskId };
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var dependent in task.SubTasks.Where(s =>
                         s.DependsOn.Contains(current, StringComparer.OrdinalIgnoreCase)))
            {
                if (!seen.Add(dependent.Id))
                {
                    continue;
                }

                if (dependent.Status == TeamSubTaskStatus.Cancelled
                    && string.Equals(dependent.Error, LegacyCascadeCancelError, StringComparison.Ordinal))
                {
                    dependent.Status = TeamSubTaskStatus.Pending;
                    dependent.Error = null;
                    dependent.CompletedAt = null;
                    revived.Add(dependent);
                }

                frontier.Enqueue(dependent.Id);
            }
        }

        return revived;
    }

    /// <summary>
    /// Returns the running subtask whose declared write scope overlaps <paramref name="candidate"/>'s, if any.
    /// Undeclared scopes never conflict.
    /// </summary>
    public static TeamSubTask? FindWriteScopeConflict(
        TeamSubTask candidate,
        IEnumerable<TeamSubTask> running)
    {
        if (candidate.WriteScope is not { Count: > 0 })
        {
            return null;
        }

        foreach (var other in running)
        {
            if (string.Equals(other.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)
                || other.WriteScope is not { Count: > 0 })
            {
                continue;
            }

            if (candidate.WriteScope.Any(a => other.WriteScope.Any(b => ScopesOverlap(a, b))))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>
    /// Conservative overlap test on workspace-relative paths / globs: the literal prefix before the first
    /// wildcard of one entry must be a path prefix of the other (or vice versa).
    /// </summary>
    public static bool ScopesOverlap(string a, string b)
    {
        var left = LiteralPrefix(a);
        var right = LiteralPrefix(b);
        if (left.Length == 0 || right.Length == 0)
        {
            return true;
        }

        return IsPathPrefix(left, right) || IsPathPrefix(right, left);
    }

    private static string LiteralPrefix(string scope)
    {
        var normalized = NormalizeScope(scope);
        var wildcard = normalized.IndexOfAny(['*', '?', '[', '{']);
        if (wildcard < 0)
        {
            return normalized;
        }

        var prefix = normalized[..wildcard];
        var slash = prefix.LastIndexOf('/');
        return slash < 0 ? "" : prefix[..slash];
    }

    private static bool IsPathPrefix(string prefix, string path) =>
        string.Equals(prefix, path, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeScope(string scope)
    {
        var s = scope.Trim().Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal))
        {
            s = s[2..];
        }

        return s.TrimEnd('/');
    }

    public static List<string> ParseWriteScope(string? raw) =>
        TeamToolHelpers.ParseArtifactRefs(raw)
            .Select(NormalizeScope)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string BuildWorkerMessage(TeamTask task, TeamSubTask sub)
    {
        var continuing = sub.ContinueSession && sub.Iteration > 1;
        var sb = new StringBuilder();
        if (continuing)
        {
            sb.AppendLine(
                "You are continuing your previous attempt in this same session — your earlier reads, edits and "
                + "result are above. Apply the new instructions below without redoing finished work.");
            sb.AppendLine();
        }

        sb.AppendLine("## Goal");
        sb.AppendLine(task.Goal);
        sb.AppendLine();
        sb.AppendLine("## Subtask");
        sb.AppendLine($"{sub.Title} ({sub.Id}) — attempt {sub.Iteration}");
        if (!string.IsNullOrWhiteSpace(sub.RedispatchReason))
        {
            sb.AppendLine($"Redispatch reason: {sub.RedispatchReason}");
        }

        sb.AppendLine();
        sb.AppendLine("## Handoff");
        sb.AppendLine(string.IsNullOrWhiteSpace(sub.Handoff) ? "(none — use team goal)" : sub.Handoff);

        sb.AppendLine();
        sb.AppendLine("## Facts");
        sb.AppendLine(string.IsNullOrWhiteSpace(sub.Facts) ? "(none)" : sub.Facts);

        sb.AppendLine();
        sb.AppendLine("## Constraints");
        sb.AppendLine(string.IsNullOrWhiteSpace(sub.Constraints) ? "(none)" : sub.Constraints);

        sb.AppendLine();
        sb.AppendLine("## Acceptance");
        sb.AppendLine(
            string.IsNullOrWhiteSpace(sub.AcceptanceCriteria)
                ? "(none specified — infer from handoff / goal)"
                : sub.AcceptanceCriteria);

        sb.AppendLine();
        sb.AppendLine("## Artifacts");
        if (sub.ArtifactRefs is { Count: > 0 })
        {
            foreach (var reference in sub.ArtifactRefs.Where(a => !string.IsNullOrWhiteSpace(a)))
            {
                sb.AppendLine("- " + reference.Trim());
            }
        }
        else
        {
            sb.AppendLine("(none)");
        }

        AppendUpstreamResults(sb, task, sub);
        AppendWriteCoordination(sb, task, sub);

        if (!continuing && !string.IsNullOrWhiteSpace(sub.PrevResultSummary) && sub.Iteration > 1)
        {
            sb.AppendLine();
            sb.AppendLine("## PrevSummary");
            sb.AppendLine(sub.PrevResultSummary);
        }

        if (!continuing && !string.IsNullOrWhiteSpace(sub.PrevFindings) && sub.Iteration > 1)
        {
            sb.AppendLine();
            sb.AppendLine("## FullFindings");
            sb.AppendLine(sub.PrevFindings);
        }

        sb.AppendLine();
        sb.AppendLine("You may call team_progress / team_memory to inspect shared task state.");
        sb.AppendLine("Prefer team_report_result when finished. Do not call team_dispatch / team_submit_result / sessions_*.");
        sb.AppendLine();
        sb.AppendLine("## Result format (required if not using team_report_result)");
        sb.AppendLine(
            "When finished without team_report_result, your last assistant message MUST be a ## Result block with a status: line "
            + "(completed|failed|blocked|needs_leader). Do not stop on a progress note.");
        return sb.ToString();
    }

    private static void AppendUpstreamResults(StringBuilder sb, TeamTask task, TeamSubTask sub)
    {
        var upstream = sub.DependsOn
            .Select(id => task.SubTasks.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)))
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();
        if (upstream.Count == 0)
        {
            return;
        }

        var perDependency = Math.Max(UpstreamMinCharsPerDependency, UpstreamTotalChars / upstream.Count);
        sb.AppendLine();
        sb.AppendLine("## Upstream results (subtasks this one depends on)");
        foreach (var dep in upstream)
        {
            sb.AppendLine($"### {dep.Id} · {dep.Title} [{dep.Status}]");
            sb.AppendLine(Clip(dep.Result ?? dep.Error ?? "(no result text)", perDependency));
            if (dep.ArtifactRefs is { Count: > 0 })
            {
                sb.AppendLine("artifacts: " + string.Join(", ", dep.ArtifactRefs));
            }
        }
    }

    private static void AppendWriteCoordination(StringBuilder sb, TeamTask task, TeamSubTask sub)
    {
        var siblings = task.SubTasks
            .Where(s => s.Status == TeamSubTaskStatus.Running
                        && !string.Equals(s.Id, sub.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (sub.WriteScope is not { Count: > 0 } && siblings.Count == 0)
        {
            return;
        }

        sb.AppendLine();
        sb.AppendLine("## Write coordination");
        if (sub.WriteScope is { Count: > 0 })
        {
            sb.AppendLine("Your declared write scope: " + string.Join(", ", sub.WriteScope));
            sb.AppendLine("Keep edits inside it; if you must change other files, say so in findings.");
        }

        if (siblings.Count > 0)
        {
            sb.AppendLine("Teammates working concurrently in the same workspace:");
            foreach (var sibling in siblings)
            {
                var scope = sibling.WriteScope is { Count: > 0 }
                    ? string.Join(", ", sibling.WriteScope)
                    : "(undeclared)";
                sb.AppendLine($"- {sibling.Id} · {sibling.Title} — writes: {scope}");
            }

            sb.AppendLine(
                "Files a teammate is editing are locked; a write to one fails with 'File locked by teammate'. "
                + "Do not wait or retry in a loop — work on other files, share contracts via team_memory, "
                + "or report status: needs_leader.");
        }
    }

    /// <summary>Truncates while keeping line structure (for multi-line results shown to models).</summary>
    public static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        text = text.Trim();
        return text.Length <= max ? text : text[..max] + "\n…(truncated)";
    }

    public static string Truncate(string? text, int max = 400)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    public static bool IsTerminal(TeamTaskStatus status) =>
        status is TeamTaskStatus.Succeeded or TeamTaskStatus.Failed or TeamTaskStatus.Cancelled;

    public static bool IsWorkerFinished(TeamSubTaskStatus status) =>
        status is TeamSubTaskStatus.Succeeded or TeamSubTaskStatus.Failed or TeamSubTaskStatus.Cancelled;
}
