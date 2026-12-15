using System.IO;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services;

public enum ComposerMentionKind
{
    File,
    Skill,
    Mcp
}

public readonly record struct ComposerMentionSpan(
    int Start,
    int Length,
    string InsertText,
    string DisplayName,
    string RelativePath,
    ComposerMentionKind Kind,
    WorkspaceFileIconKind IconKind);

/// <summary>
/// Parses composer mention tokens (<c>@path</c>, <c>//skill:</c>, <c>//mcp:</c>) for chat rendering.
/// FlowDocument chip hydrate/serialize was removed after the React composer migration.
/// </summary>
public static class ComposerMentionDocument
{
    private const string SkillPrefix = "//skill:";
    private const string McpPrefix = "//mcp:";

    public static IReadOnlyList<ComposerMentionSpan> ParseMentions(
        string composerText,
        int excludeStart = -1,
        int excludeEnd = -1)
    {
        if (string.IsNullOrEmpty(composerText))
        {
            return Array.Empty<ComposerMentionSpan>();
        }

        var spans = new List<ComposerMentionSpan>();
        var i = 0;
        while (i < composerText.Length)
        {
            if (TryReadFileMention(composerText, i, excludeStart, excludeEnd, out var fileMention))
            {
                spans.Add(fileMention);
                i += fileMention.Length;
                continue;
            }

            if (TryReadPrefixedMention(
                    composerText,
                    i,
                    SkillPrefix,
                    ComposerMentionKind.Skill,
                    excludeStart,
                    excludeEnd,
                    out var skillMention))
            {
                spans.Add(skillMention);
                i += skillMention.Length;
                continue;
            }

            if (TryReadPrefixedMention(
                    composerText,
                    i,
                    McpPrefix,
                    ComposerMentionKind.Mcp,
                    excludeStart,
                    excludeEnd,
                    out var mcpMention))
            {
                spans.Add(mcpMention);
                i += mcpMention.Length;
                continue;
            }

            i++;
        }

        return spans;
    }

    private static bool TryReadFileMention(
        string composerText,
        int index,
        int excludeStart,
        int excludeEnd,
        out ComposerMentionSpan mention)
    {
        mention = default;
        if (composerText[index] != '@'
            || (index > 0 && IsEmbeddedAtSign(composerText[index - 1])))
        {
            return false;
        }

        var pathStart = index + 1;
        var pathEnd = pathStart;
        while (pathEnd < composerText.Length && !char.IsWhiteSpace(composerText[pathEnd]))
        {
            pathEnd++;
        }

        if (pathEnd == pathStart)
        {
            return false;
        }

        var relative = composerText[pathStart..pathEnd].Replace('\\', '/');
        var length = IncludeTrailingSpace(composerText, index, pathEnd);
        if (IsExcluded(index, length, excludeStart, excludeEnd))
        {
            return false;
        }

        var isFolder = relative.EndsWith('/');
        var displayPath = relative.TrimEnd('/');
        var displayName = Path.GetFileName(displayPath);
        if (string.IsNullOrEmpty(displayName))
        {
            displayName = displayPath;
        }

        mention = new ComposerMentionSpan(
            Start: index,
            Length: length,
            InsertText: composerText.AsSpan(index, length).ToString(),
            DisplayName: displayName,
            RelativePath: relative,
            Kind: ComposerMentionKind.File,
            IconKind: WorkspaceFileIconResolver.Resolve(
                displayName,
                relative,
                isDirectory: isFolder,
                isPlaceholder: false));
        return true;
    }

    private static bool TryReadPrefixedMention(
        string composerText,
        int index,
        string prefix,
        ComposerMentionKind kind,
        int excludeStart,
        int excludeEnd,
        out ComposerMentionSpan mention)
    {
        mention = default;
        if (!IsWordStart(composerText, index)
            || index + prefix.Length >= composerText.Length
            || !composerText.AsSpan(index).StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var idStart = index + prefix.Length;
        if (idStart >= composerText.Length || char.IsWhiteSpace(composerText[idStart]))
        {
            return false;
        }

        var idEnd = idStart;
        while (idEnd < composerText.Length && !char.IsWhiteSpace(composerText[idEnd]))
        {
            idEnd++;
        }

        var id = composerText[idStart..idEnd];
        var length = IncludeTrailingSpace(composerText, index, idEnd);
        if (IsExcluded(index, length, excludeStart, excludeEnd))
        {
            return false;
        }

        mention = new ComposerMentionSpan(
            Start: index,
            Length: length,
            InsertText: composerText.AsSpan(index, length).ToString(),
            DisplayName: id,
            RelativePath: id,
            Kind: kind,
            IconKind: WorkspaceFileIconKind.File);
        return true;
    }

    private static int IncludeTrailingSpace(string composerText, int start, int tokenEnd)
    {
        var length = tokenEnd - start;
        if (tokenEnd < composerText.Length && composerText[tokenEnd] == ' ')
        {
            length++;
        }

        return length;
    }

    private static bool IsExcluded(int start, int length, int excludeStart, int excludeEnd) =>
        excludeStart >= 0
        && excludeEnd > excludeStart
        && start < excludeEnd
        && start + length > excludeStart;

    private static bool IsWordStart(string composerText, int index) =>
        index == 0 || char.IsWhiteSpace(composerText[index - 1]);

    private static bool IsEmbeddedAtSign(char previous) =>
        char.IsLetterOrDigit(previous) || previous is '.' or '_' or '-';
}
