using System.Text.RegularExpressions;
using Athlon.Agent.Core.Teams;

namespace Athlon.Agent.Infrastructure.Teams;

internal static class TeamVerifyGates
{
    // ASCII-letter lookarounds instead of \b: .NET treats CJK as word characters, so "修复bug" has no \b
    // before "bug". "build" alone is excluded — "build a report" is not a code change.
    private static readonly Regex CodeGoalHint = new(
        @"(?<![A-Za-z])(fix(es|ed|ing)?|implement(s|ed|ing|ation)?|refactor(s|ed|ing)?|patch(es|ed)?|pull request|"
        + @"compile|unit tests?|tests?|bugs?|build (fails|failure|error|break)s?)(?![A-Za-z])"
        + "|修复|修改代码|改代码|写代码|实现|重构|补丁|编译|单元测试|测试用例|跑测试|缺陷|代码改动",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex VerdictLine = new(
        @"^\s*(?:\*\*)?verdict(?:\*\*)?\s*[:：]\s*(?:\*\*)?(pass|fail)(?:\*\*)?\s*\.?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    public static bool LooksLikeCodeGoal(TeamTask task)
    {
        if (CodeGoalHint.IsMatch(task.Goal ?? ""))
        {
            return true;
        }

        foreach (var sub in task.SubTasks)
        {
            if (CodeGoalHint.IsMatch(sub.Title ?? "")
                || CodeGoalHint.IsMatch(sub.Handoff ?? "")
                || CodeGoalHint.IsMatch(sub.AcceptanceCriteria ?? ""))
            {
                return true;
            }
        }

        return false;
    }

    public static bool AnyVerdictPresent(TeamTask task) =>
        task.SubTasks.Any(s =>
            (!string.IsNullOrWhiteSpace(s.Result) && VerdictLine.IsMatch(s.Result))
            || (!string.IsNullOrWhiteSpace(s.PrevFindings) && VerdictLine.IsMatch(s.PrevFindings)));

    public static bool HasSucceededVerifyPass(TeamTask task)
    {
        foreach (var sub in task.SubTasks.Where(s => s.Status == TeamSubTaskStatus.Succeeded))
        {
            if (string.IsNullOrWhiteSpace(sub.Result))
            {
                continue;
            }

            var parsed = TeamMemberResultParser.Parse(sub.Result);
            if (string.Equals(parsed.Verdict, "pass", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool RequiresVerifyPass(TeamTask task) =>
        LooksLikeCodeGoal(task) || AnyVerdictPresent(task);
}
