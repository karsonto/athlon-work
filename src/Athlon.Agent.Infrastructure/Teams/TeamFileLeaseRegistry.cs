using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Athlon.Agent.Infrastructure.Teams;

/// <summary>
/// Per-task write leases so parallel Workers sharing one workspace cannot silently overwrite each
/// other's files. The first subtask to write a path holds it until its run ends.
/// </summary>
public static class TeamFileLeaseRegistry
{
    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> Leases =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex PatchFileHeader = new(
        @"^\*\*\* (?:Update|Add|Delete) File:\s*(.+?)\s*$|^\*\*\* Move to:\s*(.+?)\s*$|^\+\+\+ (?:b/)?(.+?)\s*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Leases every path for <paramref name="subTaskId"/>. Returns the first conflicting (path, holder)
    /// without acquiring anything when another subtask already holds one of them.
    /// </summary>
    public static (string Path, string HolderSubTaskId)? TryAcquire(
        string rootSessionId,
        string taskId,
        string subTaskId,
        IReadOnlyCollection<string> normalizedPaths)
    {
        if (normalizedPaths.Count == 0)
        {
            return null;
        }

        var table = Leases.GetOrAdd(Key(rootSessionId, taskId), static _ => new(StringComparer.OrdinalIgnoreCase));
        lock (table)
        {
            foreach (var path in normalizedPaths)
            {
                if (table.TryGetValue(path, out var holder)
                    && !string.Equals(holder, subTaskId, StringComparison.OrdinalIgnoreCase))
                {
                    return (path, holder);
                }
            }

            foreach (var path in normalizedPaths)
            {
                table[path] = subTaskId;
            }
        }

        return null;
    }

    public static void ReleaseAll(string rootSessionId, string taskId, string subTaskId)
    {
        if (!Leases.TryGetValue(Key(rootSessionId, taskId), out var table))
        {
            return;
        }

        lock (table)
        {
            foreach (var path in table.Where(kv => string.Equals(kv.Value, subTaskId, StringComparison.OrdinalIgnoreCase))
                         .Select(kv => kv.Key)
                         .ToList())
            {
                table.Remove(path);
            }
        }
    }

    public static void ReleaseTask(string rootSessionId, string taskId) =>
        Leases.TryRemove(Key(rootSessionId, taskId), out _);

    /// <summary>Workspace-relative / absolute target paths of a write-tool call (empty when not a write tool).</summary>
    public static IReadOnlyList<string> ExtractWriteTargets(string toolName, string? pathArg, string? patchArg)
    {
        switch (toolName)
        {
            case "file_write":
            case "file_edit":
                return string.IsNullOrWhiteSpace(pathArg) ? [] : [pathArg.Trim()];
            case "apply_patch":
            {
                if (!string.IsNullOrWhiteSpace(pathArg))
                {
                    return [pathArg.Trim()];
                }

                if (string.IsNullOrWhiteSpace(patchArg))
                {
                    return [];
                }

                // V4A bodies can contain "+++" content lines; only trust unified-diff headers outside V4A.
                var isV4A = patchArg.Contains("*** Begin Patch", StringComparison.Ordinal);
                return PatchFileHeader.Matches(patchArg)
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value
                        : m.Groups[2].Success ? m.Groups[2].Value
                        : isV4A ? "" : m.Groups[3].Value)
                    .Select(p => p.Trim())
                    .Where(p => p.Length > 0 && !string.Equals(p, "/dev/null", StringComparison.Ordinal))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            default:
                return [];
        }
    }

    public static string NormalizePath(string path, string? workspaceRoot)
    {
        var candidate = path.Trim().Replace('\\', '/');
        try
        {
            if (!string.IsNullOrWhiteSpace(workspaceRoot) && !Path.IsPathRooted(candidate))
            {
                candidate = Path.Combine(workspaceRoot, candidate);
            }

            candidate = Path.GetFullPath(candidate);
        }
        catch
        {
            // Remote (SSH) or malformed paths: fall back to the slash-normalized string.
        }

        return candidate.Replace('\\', '/').TrimEnd('/');
    }

    private static string Key(string rootSessionId, string taskId) => rootSessionId + "\n" + taskId;
}
