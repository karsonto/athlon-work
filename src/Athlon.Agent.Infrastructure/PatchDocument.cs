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

                return PatchApplyResult.Fail(FormatMissing(chunk.OldLines));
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
        var shown = lines.Take(12).Select(line => line.Length > 200 ? line[..200] : line);
        var text = string.Join('\n', shown);
        if (lines.Count > 12)
        {
            text += "\n...";
        }

        return "Failed to find expected lines:\n" + text;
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
