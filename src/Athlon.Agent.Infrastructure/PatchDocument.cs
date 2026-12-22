namespace Athlon.Agent.Infrastructure;

internal enum PatchFileKind
{
    Update,
    Add,
    Delete
}

internal enum PatchApplyStatus
{
    Changed,
    AlreadyApplied,
    Unchanged
}

/// <param name="Anchor">Innermost <c>@@</c> context line; the chunk is searched after it.</param>
/// <param name="StartsSection">
/// First chunk of a later <c>*** Update File</c> section for a path already patched in this
/// document. Earlier sections are applied before it is matched.
/// </param>
/// <param name="AnchorChain">Stacked <c>@@</c> lines (outer to inner) when more than one was given.</param>
internal sealed record PatchChunk(
    string? Anchor,
    IReadOnlyList<UnifiedDiffLine> Lines,
    bool EndOfFile,
    int SearchStart,
    bool RetryFromBeginning,
    bool StartsSection = false,
    IReadOnlyList<string>? AnchorChain = null)
{
    public IReadOnlyList<string> OldLines { get; } = Lines
        .Where(line => line.Kind is UnifiedDiffLineKind.Context or UnifiedDiffLineKind.Remove)
        .Select(line => line.Text)
        .ToArray();

    public IReadOnlyList<string> NewLines { get; } = Lines
        .Where(line => line.Kind is UnifiedDiffLineKind.Context or UnifiedDiffLineKind.Add)
        .Select(line => line.Text)
        .ToArray();

    public IReadOnlyList<string> Anchors =>
        AnchorChain is { Count: > 0 } ? AnchorChain : string.IsNullOrEmpty(Anchor) ? [] : [Anchor];
}

internal sealed record PatchFile(
    PatchFileKind Kind,
    string Path,
    string? MoveTo,
    IReadOnlyList<PatchChunk> Chunks,
    bool OmitTrailingNewline)
{
    public int HunkCount => Chunks.Count;
}

/// <param name="Text">Patched text with LF line breaks.</param>
/// <param name="DiskText">
/// Patched text ready to write: untouched lines keep their own terminators and new lines use the
/// file's dominant one. Files with nonstandard terminators (<c>\r\r\n</c>, lone <c>\r</c>) become LF.
/// </param>
internal readonly record struct PatchApplyResult(PatchApplyStatus Status, string Text, string? Error, string? DiskText = null)
{
    public bool Succeeded => Error is null;

    public string TextForDisk => DiskText ?? Text;

    public static PatchApplyResult Fail(string error) =>
        new(PatchApplyStatus.Unchanged, string.Empty, error);
}

internal static class PatchApplier
{
    public static PatchApplyResult Apply(string content, PatchFile file)
    {
        var normalized = TextLineEndings.NormalizeToLf(content);
        var hadTrailingNewline = normalized.EndsWith('\n');
        var nonstandard = TextLineEndings.IsNonstandard(content);
        var defaultEol = nonstandard ? "\n" : TextLineEndings.DetectDominant(content) ?? "\n";
        var fileLines = Split(normalized);
        var eols = nonstandard ? null : SplitTerminators(content, fileLines.Count);
        var replacements = new List<Replacement>();
        var changed = false;
        var alreadyApplied = 0;
        var lineIndex = 0;

        foreach (var chunk in file.Chunks)
        {
            if (chunk.StartsSection)
            {
                if (replacements.Count > 0)
                {
                    if (Commit(fileLines, eols, replacements, defaultEol) is { } overlap)
                    {
                        return PatchApplyResult.Fail(overlap);
                    }

                    changed = true;
                }

                lineIndex = 0;
            }

            var start = chunk.RetryFromBeginning ? chunk.SearchStart : lineIndex;
            var anchors = chunk.Anchors;
            if (anchors.Count > 0)
            {
                var anchorStart = SeekAnchors(fileLines, anchors, start);
                if (anchorStart is null && start > 0)
                {
                    anchorStart = SeekAnchors(fileLines, anchors, 0);
                }

                if (anchorStart is null)
                {
                    return PatchApplyResult.Fail($"Failed to find context '{string.Join("' > '", anchors)}'");
                }

                start = anchorStart.Value;
            }

            if (chunk.OldLines.Count == 0)
            {
                if (chunk.NewLines.Count == 0)
                {
                    continue;
                }

                // With an @@ anchor the lines go directly below the anchor line; without one (or
                // with *** End of File) they are appended to the end of the file.
                var insertAt = anchors.Count > 0 && !chunk.EndOfFile ? start : fileLines.Count;
                replacements.Add(new Replacement(insertAt, 0, chunk.NewLines.ToArray()));
                if (!chunk.RetryFromBeginning)
                {
                    lineIndex = insertAt;
                }

                continue;
            }

            var found = PatchLineMatcher.Seek(fileLines, chunk.OldLines, start, chunk.EndOfFile, out var kind);
            if (found is null && start > 0 && !chunk.EndOfFile
                && (chunk.RetryFromBeginning || chunk.StartsSection))
            {
                found = PatchLineMatcher.Seek(fileLines, chunk.OldLines, 0, eof: false, out kind);
            }

            if (found is null)
            {
                if (IsAlreadyApplied(fileLines, chunk, start))
                {
                    alreadyApplied++;
                    continue;
                }

                return PatchApplyResult.Fail(FormatMismatch(fileLines, chunk, start));
            }

            var inserted = kind == PatchLineMatcher.LineMatch.Exact
                ? chunk.NewLines.ToArray()
                : RebuildKeepingFileContext(fileLines, found.Value, chunk);
            replacements.Add(new Replacement(found.Value, chunk.OldLines.Count, inserted));
            if (!chunk.RetryFromBeginning)
            {
                lineIndex = found.Value + chunk.OldLines.Count;
            }
        }

        if (replacements.Count > 0)
        {
            if (Commit(fileLines, eols, replacements, defaultEol) is { } overlap)
            {
                return PatchApplyResult.Fail(overlap);
            }

            changed = true;
        }

        if (!changed)
        {
            return alreadyApplied > 0
                ? new PatchApplyResult(PatchApplyStatus.AlreadyApplied, content, null, content)
                : new PatchApplyResult(PatchApplyStatus.Unchanged, content, null, content);
        }

        var trailing = !file.OmitTrailingNewline && (hadTrailingNewline || file.Kind == PatchFileKind.Add);
        var patched = Join(fileLines, trailing);
        if (string.Equals(patched, normalized, StringComparison.Ordinal))
        {
            return new PatchApplyResult(PatchApplyStatus.Unchanged, content, null, content);
        }

        var disk = eols is null ? patched : JoinWithTerminators(fileLines, eols, trailing, defaultEol);
        return new PatchApplyResult(PatchApplyStatus.Changed, patched, null, disk);
    }

    /// <summary>Finds stacked anchors in order and returns the line after the innermost one.</summary>
    private static int? SeekAnchors(IReadOnlyList<string> fileLines, IReadOnlyList<string> anchors, int start)
    {
        var at = start;
        foreach (var anchor in anchors)
        {
            var found = PatchLineMatcher.Seek(fileLines, [anchor], at, eof: false, out _);
            if (found is null)
            {
                return null;
            }

            at = found.Value + 1;
        }

        return at;
    }

    /// <summary>
    /// A chunk counts as already applied only when its result is present and nothing it removes
    /// is ambiguous: a pure removal must be bracketed by context on both sides, otherwise a typo
    /// in a removed line would be reported as success while the file stays unchanged.
    /// </summary>
    private static bool IsAlreadyApplied(IReadOnlyList<string> fileLines, PatchChunk chunk, int start)
    {
        if (!chunk.Lines.Any(line => line.Kind == UnifiedDiffLineKind.Add))
        {
            var firstRemove = IndexOf(chunk.Lines, UnifiedDiffLineKind.Remove, fromEnd: false);
            var lastRemove = IndexOf(chunk.Lines, UnifiedDiffLineKind.Remove, fromEnd: true);
            var hasLeading = chunk.Lines.Take(firstRemove).Any(line => line.Kind == UnifiedDiffLineKind.Context);
            var hasTrailing = chunk.Lines.Skip(lastRemove + 1).Any(line => line.Kind == UnifiedDiffLineKind.Context);
            if (!hasLeading || !hasTrailing)
            {
                return false;
            }
        }

        var found = PatchLineMatcher.Seek(fileLines, chunk.NewLines, start, chunk.EndOfFile, out _);
        if (found is null && start > 0 && !chunk.EndOfFile)
        {
            found = PatchLineMatcher.Seek(fileLines, chunk.NewLines, 0, eof: false, out _);
        }

        return found is not null;
    }

    private static int IndexOf(IReadOnlyList<UnifiedDiffLine> lines, UnifiedDiffLineKind kind, bool fromEnd)
    {
        if (fromEnd)
        {
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                if (lines[i].Kind == kind)
                {
                    return i;
                }
            }

            return -1;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == kind)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Applies pending replacements bottom-up. Returns an error when two hunks overlap.</summary>
    private static string? Commit(
        List<string> fileLines,
        List<string>? eols,
        List<Replacement> replacements,
        string defaultEol)
    {
        var ordered = replacements
            .OrderBy(item => item.Start)
            .ThenBy(item => item.OldLength)
            .ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            var previous = ordered[i - 1];
            var current = ordered[i];
            if (current.Start < previous.Start + previous.OldLength)
            {
                return $"Two hunks change overlapping lines near line {current.Start + 1}. "
                    + "Merge them into one hunk, or re-read the file and regenerate the patch.";
            }
        }

        // Bottom-up keeps earlier indices valid. At one position, the replacement goes in before
        // the pure insertion so the inserted lines end up above the replaced block.
        foreach (var replacement in ordered
                     .OrderByDescending(item => item.Start)
                     .ThenByDescending(item => item.OldLength))
        {
            var removeCount = Math.Min(replacement.OldLength, fileLines.Count - replacement.Start);
            fileLines.RemoveRange(replacement.Start, removeCount);
            fileLines.InsertRange(replacement.Start, replacement.Lines);
            if (eols is not null)
            {
                eols.RemoveRange(replacement.Start, removeCount);
                eols.InsertRange(replacement.Start, Enumerable.Repeat(defaultEol, replacement.Lines.Count));
            }
        }

        replacements.Clear();
        return null;
    }

    private static string[] RebuildKeepingFileContext(IReadOnlyList<string> fileLines, int start, PatchChunk chunk)
    {
        var rebuilt = new List<string>();
        var oldOffset = 0;
        foreach (var line in chunk.Lines)
        {
            switch (line.Kind)
            {
                case UnifiedDiffLineKind.Context:
                    rebuilt.Add(fileLines[start + oldOffset]);
                    oldOffset++;
                    break;
                case UnifiedDiffLineKind.Remove:
                    oldOffset++;
                    break;
                case UnifiedDiffLineKind.Add:
                    rebuilt.Add(line.Text);
                    break;
            }
        }

        return rebuilt.ToArray();
    }

    private static string FormatMissing(IReadOnlyList<string> lines)
    {
        return "Failed to find expected lines:\n" + FormatLines(lines);
    }

    /// <summary>
    /// Builds the mismatch report for a chunk that matched nowhere.
    ///
    /// The old message only echoed the lines the patch expected, which told the caller nothing about
    /// *why* they were not there — the file was already read, the model had a picture of it, and it
    /// still could not see the difference. Most mismatches are one reworded comment, an indentation
    /// that is tabs here and spaces there, or a line the model remembered but the file no longer has,
    /// and none of those are visible from the expected side alone. Finding the closest place in the
    /// file and printing both sides turns "it failed" into "line 42 says X, you expected Y".
    /// </summary>
    private static string FormatMismatch(IReadOnlyList<string> fileLines, PatchChunk chunk, int start)
    {
        var expected = chunk.OldLines;
        var report = new System.Text.StringBuilder();
        report.Append("Failed to find expected lines:\n").Append(FormatLines(expected));

        if (fileLines.Count == 0)
        {
            report.Append("\n\nThe file is empty.");
            return report.ToString();
        }

        if (expected.Count == 0)
        {
            return report.ToString();
        }

        var best = FindClosestBlock(fileLines, expected, Math.Clamp(start, 0, Math.Max(0, fileLines.Count - 1)));
        if (best is not { } hit)
        {
            report.Append("\n\nNo part of the file resembles these lines.");
            return report.ToString();
        }

        var (at, score) = hit;
        if (score == 0)
        {
            report.Append("\n\nNo part of the file resembles these lines.");
            return report.ToString();
        }

        report.Append($"\n\nClosest match is around line {at + 1} ({score}/{expected.Count} lines equal after whitespace normalization).");

        // Show the first divergence first: that is the line the caller has to reconcile, and burying
        // it under a full block diff makes the report long enough to be skipped.
        var firstDifference = -1;
        for (var j = 0; j < expected.Count && at + j < fileLines.Count; j++)
        {
            if (!string.Equals(fileLines[at + j], expected[j], StringComparison.Ordinal))
            {
                firstDifference = j;
                break;
            }
        }

        if (firstDifference >= 0)
        {
            report.Append($"\nFirst difference at expected line {firstDifference + 1}:");
            report.Append("\n  patch expects: ").Append(Describe(expected[firstDifference]));
            report.Append("\n  file has:      ").Append(
                Describe(ResolveReportedFileLine(fileLines, expected[firstDifference], at, firstDifference)));
        }

        report.Append("\n\nFile at that place:");
        var from = Math.Max(0, at - 2);
        var to = Math.Min(fileLines.Count, at + expected.Count + 2);
        for (var i = from; i < to; i++)
        {
            report.Append('\n').Append(i + 1).Append(": ").Append(Describe(fileLines[i]));
        }

        return report.ToString();
    }

    /// <summary>
    /// Index of the file lines that share the most lines with <paramref name="expected"/>, compared
    /// after whitespace and typographic normalization. Windowed rather than exact: the point is to
    /// locate the place the caller meant even when it has drifted by a line or a space.
    /// </summary>
    private static (int Index, int Score)? FindClosestBlock(
        IReadOnlyList<string> fileLines,
        IReadOnlyList<string> expected,
        int start)
    {
        var bestIndex = -1;
        var bestScore = 0;
        var bestExact = 0;
        var bestFirstLineExact = false;
        for (var i = 0; i < fileLines.Count; i++)
        {
            var score = 0;
            var exact = 0;
            for (var j = 0; j < expected.Count && i + j < fileLines.Count; j++)
            {
                if (string.Equals(fileLines[i + j], expected[j], StringComparison.Ordinal))
                {
                    exact++;
                    score += 2;
                }
                else if (PatchLineMatcher.LineEqualsNormalized(fileLines[i + j], expected[j]))
                {
                    score++;
                }
            }

            var firstLineExact = expected.Count > 0
                && i < fileLines.Count
                && string.Equals(fileLines[i], expected[0], StringComparison.Ordinal);
            // Exact context matches beat a same-length window at the top of the file, so a
            // one-line case mismatch is reported against the neighbouring file line.
            if (score > bestScore
                || (score == bestScore && exact > bestExact)
                || (score == bestScore && exact == bestExact && firstLineExact && !bestFirstLineExact)
                || (score == bestScore && exact == bestExact && firstLineExact == bestFirstLineExact
                    && score > 0 && bestIndex >= 0
                    && Math.Abs(i - start) < Math.Abs(bestIndex - start)))
            {
                bestScore = score;
                bestExact = exact;
                bestFirstLineExact = firstLineExact;
                bestIndex = i;
            }
        }

        return bestIndex < 0 ? null : (bestIndex, bestScore);
    }

    private static string ResolveReportedFileLine(
        IReadOnlyList<string> fileLines,
        string expectedLine,
        int at,
        int firstDifference)
    {
        if (at + firstDifference < fileLines.Count)
        {
            var aligned = fileLines[at + firstDifference];
            if (string.Equals(aligned, expectedLine, StringComparison.OrdinalIgnoreCase))
            {
                return aligned;
            }
        }

        var from = Math.Max(0, at - 2);
        var to = Math.Min(fileLines.Count, at + firstDifference + 3);
        for (var i = from; i < to; i++)
        {
            if (string.Equals(fileLines[i], expectedLine, StringComparison.OrdinalIgnoreCase))
            {
                return fileLines[i];
            }
        }

        return at + firstDifference < fileLines.Count
            ? fileLines[at + firstDifference]
            : "<end of file>";
    }

    /// <summary>
    /// Renders a line so that whitespace differences are visible: trailing spaces and tabs are the
    /// single most common cause of an "invisible" mismatch, and they are unreadable when printed raw.
    /// </summary>
    private static string Describe(string line)
    {
        if (line.Length == 0)
        {
            return "<empty line>";
        }

        var trimmed = line.Length > 200 ? line[..200] + "…" : line;
        var builder = new System.Text.StringBuilder(trimmed.Length + 8);
        foreach (var c in trimmed)
        {
            builder.Append(c switch
            {
                '\t' => "\\t",
                '\r' => "\\r",
                _ => c.ToString()
            });
        }

        if (line.Length != line.TrimEnd().Length)
        {
            builder.Append(" [has trailing whitespace]");
        }

        return builder.ToString();
    }

    private static string FormatLines(IReadOnlyList<string> lines)
    {
        var shown = lines.Take(12).Select(line => line.Length > 200 ? line[..200] : line);
        var text = string.Join('\n', shown);
        if (lines.Count > 12)
        {
            text += "\n...";
        }

        return text;
    }

    private static List<string> Split(string normalized)
    {
        if (normalized.Length == 0)
        {
            return [];
        }

        var lines = normalized.Split('\n').ToList();
        if (lines[^1].Length == 0 && normalized.EndsWith('\n'))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    /// <summary>Terminator of each line in standard (CRLF/LF only) text; "" for an unterminated last line.</summary>
    private static List<string> SplitTerminators(string content, int lineCount)
    {
        var eols = new List<string>(lineCount);
        for (var i = 0; i < content.Length && eols.Count < lineCount; i++)
        {
            if (content[i] == '\n')
            {
                eols.Add(i > 0 && content[i - 1] == '\r' ? "\r\n" : "\n");
            }
        }

        while (eols.Count < lineCount)
        {
            eols.Add(string.Empty);
        }

        return eols;
    }

    private static string Join(IReadOnlyList<string> lines, bool trailingNewline)
    {
        var text = string.Join('\n', lines);
        if (trailingNewline && text.Length > 0)
        {
            text += '\n';
        }

        return text;
    }

    private static string JoinWithTerminators(
        IReadOnlyList<string> lines,
        IReadOnlyList<string> eols,
        bool trailingNewline,
        string defaultEol)
    {
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            builder.Append(lines[i]);
            var last = i == lines.Count - 1;
            if (last && !trailingNewline)
            {
                break;
            }

            builder.Append(eols[i].Length > 0 ? eols[i] : defaultEol);
        }

        return builder.ToString();
    }

    private readonly record struct Replacement(int Start, int OldLength, IReadOnlyList<string> Lines);
}
