using System.Text;
using System.Text.RegularExpressions;

namespace Athlon.Agent.Infrastructure;

internal readonly record struct OldTextCandidate(string Text, OldTextCandidateKind Kind);

internal enum OldTextCandidateKind
{
    Exact,
    StrippedLinePrefixes,
    CrlfNormalized,
    StrippedLinePrefixesCrlf,
    LfNormalized,
    StrippedLfNormalized
}

internal enum FileEditMatchStatus
{
    Found,
    NotFound,
    NotUnique
}

internal readonly record struct FileEditMatchResult(
    FileEditMatchStatus Status,
    string MatchedOldText,
    string OriginalOldText,
    OldTextCandidateKind Kind,
    int Occurrences)
{
    public static FileEditMatchResult NotFound(string originalOldText) =>
        new(FileEditMatchStatus.NotFound, originalOldText, originalOldText, OldTextCandidateKind.Exact, 0);

    public static FileEditMatchResult NotUnique(string matchedOldText, OldTextCandidateKind kind, int occurrences) =>
        new(FileEditMatchStatus.NotUnique, matchedOldText, matchedOldText, kind, occurrences);

    public static FileEditMatchResult Found(string matchedOldText, OldTextCandidateKind kind, string originalOldText, int occurrences) =>
        new(FileEditMatchStatus.Found, matchedOldText, originalOldText, kind, occurrences);
}

internal static partial class FileEditMatcher
{
    private static readonly Regex FileReadLinePrefix = FileReadLinePrefixRegex();

    public static FileEditMatchResult TryMatch(string content, string oldText, bool replaceAll)
    {
        foreach (var candidate in EnumerateOldTextCandidates(content, oldText))
        {
            var haystack = HaystackFor(content, candidate.Kind);
            var occurrences = CountOccurrences(haystack, candidate.Text);
            if (occurrences == 0)
            {
                continue;
            }

            if (!replaceAll && occurrences != 1)
            {
                return FileEditMatchResult.NotUnique(candidate.Text, candidate.Kind, occurrences);
            }

            return FileEditMatchResult.Found(candidate.Text, candidate.Kind, oldText, occurrences);
        }

        return FileEditMatchResult.NotFound(oldText);
    }

    /// <summary>
    /// Apply a successful match and map the result to the correct on-disk line-ending style.
    /// </summary>
    public static string ApplyMatchedEdit(string content, FileEditMatchResult match, string originalNewText, bool replaceAll)
    {
        var effectiveNewText = ResolveNewText(content, originalNewText, match);

        if (TextLineEndings.IsNonstandard(content))
        {
            // Nonstandard terminators (\r\r\n, lone \r) cannot be preserved line by line; the
            // whole file is normalized to LF, as the tool description states.
            var lfContent = TextLineEndings.NormalizeToLf(content);
            var lfOld = TextLineEndings.NormalizeToLf(match.MatchedOldText);
            var lfNew = TextLineEndings.NormalizeToLf(effectiveNewText);
            return ApplyReplace(lfContent, lfOld, lfNew, replaceAll);
        }

        if (match.Kind is OldTextCandidateKind.LfNormalized or OldTextCandidateKind.StrippedLfNormalized)
        {
            return ReplaceLfMatchInPlace(content, match.MatchedOldText, effectiveNewText, replaceAll);
        }

        return ApplyReplace(content, match.MatchedOldText, effectiveNewText, replaceAll);
    }

    /// <summary>
    /// Replaces an LF-normalized match inside text that mixes CRLF and LF, touching only the
    /// matched span so every other line keeps its own terminator.
    /// </summary>
    private static string ReplaceLfMatchInPlace(string content, string lfOld, string newText, bool replaceAll)
    {
        var lfContent = new StringBuilder(content.Length);
        var origin = new List<int>(content.Length);
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
            {
                continue;
            }

            lfContent.Append(content[i]);
            origin.Add(i);
        }

        var haystack = lfContent.ToString();
        var builder = new StringBuilder(content.Length + newText.Length);
        var copiedUpTo = 0;
        var searchFrom = 0;
        while (searchFrom <= haystack.Length - lfOld.Length)
        {
            var at = haystack.IndexOf(lfOld, searchFrom, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            var start = origin[at];
            if (haystack[at] == '\n' && start > 0 && content[start - 1] == '\r')
            {
                start--;
            }

            var end = origin[at + lfOld.Length - 1] + 1;
            builder.Append(content, copiedUpTo, start - copiedUpTo);
            builder.Append(newText);
            copiedUpTo = end;
            searchFrom = at + lfOld.Length;
            if (!replaceAll)
            {
                break;
            }
        }

        builder.Append(content, copiedUpTo, content.Length - copiedUpTo);
        return builder.ToString();
    }

    public static string ApplyReplace(string content, string matchedOldText, string newText, bool replaceAll) =>
        replaceAll
            ? content.Replace(matchedOldText, newText)
            : ReplaceFirst(content, matchedOldText, newText);

    /// <summary>
    /// The replacement as it will be written: file_read line prefixes stripped when old_text had
    /// them, and line breaks converted to the file's dominant terminator so an edit never leaves
    /// LF lines inside a CRLF file (or the reverse).
    /// </summary>
    public static string ResolveNewText(string content, string originalNewText, FileEditMatchResult match)
    {
        var text = match.Kind is OldTextCandidateKind.StrippedLinePrefixes
            or OldTextCandidateKind.StrippedLinePrefixesCrlf
            or OldTextCandidateKind.StrippedLfNormalized
            ? StripFileReadLinePrefixes(originalNewText)
            : originalNewText;
        if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
        {
            return text;
        }

        if (TextLineEndings.IsNonstandard(content))
        {
            return TextLineEndings.NormalizeToLf(text);
        }

        var eol = TextLineEndings.DetectDominant(content);
        return eol is null ? text : TextLineEndings.ConvertTo(text, eol);
    }

    public static string BuildNotFoundMessage(string oldText) =>
        BuildNotFoundMessage(content: null, oldText);

    public static string BuildNotFoundMessage(string? content, string oldText)
    {
        var builder = new StringBuilder("old_text did not match the file on disk.");
        if (FileReadLinePrefix.IsMatch(oldText))
        {
            builder.Append(" Remove file_read line-number prefixes (N|) from old_text.");
        }
        else
        {
            builder.Append(" Copy exact text from the file (not from file_read's N|line format or grep path:line: output).");
        }

        builder.Append(" Check whitespace, indentation, and line endings (CRLF vs LF).");

        if (content is not null && TextLineEndings.IsNonstandard(content))
        {
            builder.Append(TextLineEndings.NonstandardEolHint());
        }

        var closestLine = TryFindClosestSimilarBlockLine(content, oldText);
        if (closestLine is > 0)
        {
            builder.Append(
                $" Closest similar block starts near line {closestLine}. Use file_read around that line, then retry or apply_patch.");
        }
        else
        {
            builder.Append(" Re-read the file and retry once, or use apply_patch with a unified diff.");
        }

        return builder.ToString();
    }

    public static string BuildNotUniqueMessage(string content, string matchedOldText, int occurrences)
    {
        var lineNumbers = CollectOccurrenceLineNumbers(content, matchedOldText, maxCount: 3);
        var builder = new StringBuilder(
            $"old_text matched {occurrences} times; it must match exactly once unless replace_all is true.");
        if (lineNumbers.Count > 0)
        {
            builder.Append(" Occurrences start near line(s) ");
            builder.Append(string.Join(", ", lineNumbers));
            builder.Append('.');
        }

        builder.Append(" Set replace_all=true, narrow old_text to a unique span, or use apply_patch.");
        return builder.ToString();
    }

    private static string HaystackFor(string content, OldTextCandidateKind kind) =>
        kind is OldTextCandidateKind.LfNormalized or OldTextCandidateKind.StrippedLfNormalized
            ? TextLineEndings.NormalizeToLf(content)
            : content;

    private static List<int> CollectOccurrenceLineNumbers(string content, string matchedOldText, int maxCount)
    {
        var lines = new List<int>(maxCount);
        if (string.IsNullOrEmpty(matchedOldText) || maxCount <= 0)
        {
            return lines;
        }

        var index = 0;
        while (lines.Count < maxCount
               && (index = content.IndexOf(matchedOldText, index, StringComparison.Ordinal)) >= 0)
        {
            lines.Add(GetOneBasedLineNumber(content, index));
            index += matchedOldText.Length;
        }

        return lines;
    }

    private static int GetOneBasedLineNumber(string content, int charIndex)
    {
        var line = 1;
        var limit = Math.Min(charIndex, content.Length);
        for (var i = 0; i < limit; i++)
        {
            if (content[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static int? TryFindClosestSimilarBlockLine(string? content, string oldText)
    {
        if (string.IsNullOrEmpty(content)
            || oldText.Length is 0 or > 800)
        {
            return null;
        }

        var needleLines = SplitLines(oldText);
        if (needleLines.Length is 0 or > 12)
        {
            return null;
        }

        var haystackLines = SplitLines(content);
        if (haystackLines.Length > 8000 || haystackLines.Length < needleLines.Length)
        {
            return null;
        }

        var anchor = needleLines.FirstOrDefault(static line => line.Length > 0);
        if (string.IsNullOrEmpty(anchor))
        {
            return null;
        }

        var bestLine = 0;
        var bestRatio = 1.0;
        for (var i = 0; i <= haystackLines.Length - needleLines.Length; i++)
        {
            if (!string.Equals(haystackLines[i], anchor, StringComparison.Ordinal))
            {
                continue;
            }

            var ratio = MismatchRatio(needleLines, haystackLines, i);
            if (ratio < bestRatio)
            {
                bestRatio = ratio;
                bestLine = i + 1;
            }
        }

        return bestRatio < 0.35 && bestLine > 0 ? bestLine : null;
    }

    private static double MismatchRatio(string[] needle, string[] haystack, int start)
    {
        var needleChars = 0;
        var mismatches = 0;
        for (var i = 0; i < needle.Length; i++)
        {
            var left = needle[i];
            var right = haystack[start + i];
            needleChars += Math.Max(left.Length, 1);
            var shared = Math.Min(left.Length, right.Length);
            mismatches += Math.Abs(left.Length - right.Length);
            for (var c = 0; c < shared; c++)
            {
                if (left[c] != right[c])
                {
                    mismatches++;
                }
            }
        }

        return needleChars == 0 ? 1.0 : (double)mismatches / needleChars;
    }

    private static string[] SplitLines(string text) =>
        TextLineEndings.NormalizeToLf(text).Split('\n');

    private static IEnumerable<OldTextCandidate> EnumerateOldTextCandidates(string content, string oldText)
    {
        yield return new OldTextCandidate(oldText, OldTextCandidateKind.Exact);

        var stripped = StripFileReadLinePrefixes(oldText);
        if (!string.Equals(stripped, oldText, StringComparison.Ordinal))
        {
            yield return new OldTextCandidate(stripped, OldTextCandidateKind.StrippedLinePrefixes);
        }

        if (!content.Contains('\r'))
        {
            yield break;
        }

        // Prefer standard CRLF candidates before LF-normalized matching so CRLF files keep CRLF.
        if (!TextLineEndings.IsNonstandard(content))
        {
            var crlf = ToCrlf(oldText);
            if (!string.Equals(crlf, oldText, StringComparison.Ordinal))
            {
                yield return new OldTextCandidate(crlf, OldTextCandidateKind.CrlfNormalized);
            }

            if (!string.Equals(stripped, oldText, StringComparison.Ordinal))
            {
                var strippedCrlf = ToCrlf(stripped);
                if (!string.Equals(strippedCrlf, stripped, StringComparison.Ordinal)
                    && !string.Equals(strippedCrlf, crlf, StringComparison.Ordinal))
                {
                    yield return new OldTextCandidate(strippedCrlf, OldTextCandidateKind.StrippedLinePrefixesCrlf);
                }
            }
        }

        var lfOld = TextLineEndings.NormalizeToLf(oldText);
        if (!string.Equals(lfOld, oldText, StringComparison.Ordinal)
            || TextLineEndings.IsNonstandard(content)
            || !string.Equals(TextLineEndings.NormalizeToLf(content), content, StringComparison.Ordinal))
        {
            yield return new OldTextCandidate(lfOld, OldTextCandidateKind.LfNormalized);

            var lfStripped = TextLineEndings.NormalizeToLf(stripped);
            if (!string.Equals(lfStripped, lfOld, StringComparison.Ordinal))
            {
                yield return new OldTextCandidate(lfStripped, OldTextCandidateKind.StrippedLfNormalized);
            }
        }
    }

    internal static string StripFileReadLinePrefixes(string text)
    {
        var normalized = TextLineEndings.NormalizeToLf(text);
        var lines = normalized.Split('\n');
        var changed = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!FileReadLinePrefix.IsMatch(line))
            {
                continue;
            }

            lines[index] = FileReadLinePrefix.Replace(line, string.Empty);
            changed = true;
        }

        if (!changed)
        {
            return text;
        }

        var joined = string.Join('\n', lines);
        return TextLineEndings.IsCrlf(text) ? joined.Replace("\n", "\r\n", StringComparison.Ordinal) : joined;
    }

    private static string ToCrlf(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? text : text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private static int CountOccurrences(string content, string oldText)
    {
        if (string.IsNullOrEmpty(oldText))
            return 0;

        var count = 0;
        var index = 0;
        while ((index = content.IndexOf(oldText, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += oldText.Length;
        }
        return count;
    }

    private static string ReplaceFirst(string content, string oldText, string newText)
    {
        var index = content.IndexOf(oldText, StringComparison.Ordinal);
        return index < 0 ? content : content[..index] + newText + content[(index + oldText.Length)..];
    }

    [GeneratedRegex(@"^\d+\|")]
    private static partial Regex FileReadLinePrefixRegex();
}
