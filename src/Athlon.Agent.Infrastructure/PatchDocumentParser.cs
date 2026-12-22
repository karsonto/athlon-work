namespace Athlon.Agent.Infrastructure;

/// <summary>
/// Cursor V4A patches (<c>*** Begin Patch</c>) and the shared apply step.
/// Unified diffs are converted into the same <see cref="PatchFile"/> shape.
/// </summary>
internal static class PatchDocumentParser
{
    private const string BeginMarker = "*** Begin Patch";
    private const string EndMarker = "*** End Patch";
    private const string AddMarker = "*** Add File:";
    private const string DeleteMarker = "*** Delete File:";
    private const string UpdateMarker = "*** Update File:";
    private const string MoveMarker = "*** Move to:";
    private const string EofMarker = "*** End of File";

    public static bool TryParseV4A(string patch, out IReadOnlyList<PatchFile> files, out string? error)
    {
        files = Array.Empty<PatchFile>();
        var lines = TextLineEndings.NormalizeToLf(patch).Split('\n');
        var parsed = new List<PatchFile>();
        string? path = null;
        PatchFileKind kind = PatchFileKind.Update;
        string? moveTo = null;
        var chunks = new List<PatchChunk>();
        ChunkBuilder? current = null;
        var sawBegin = false;
        var sawEnd = false;
        var omitTrailingNewline = false;

        void FlushChunk()
        {
            if (current is null)
            {
                return;
            }

            if (current.Lines.Count > 0 || current.EndOfFile)
            {
                chunks.Add(new PatchChunk(
                    current.Anchors.Count > 0 ? current.Anchors[^1] : null,
                    current.Lines.ToArray(),
                    current.EndOfFile,
                    SearchStart: 0,
                    RetryFromBeginning: false,
                    AnchorChain: current.Anchors.Count > 1 ? current.Anchors.ToArray() : null));
            }

            current = null;
        }

        void FlushFile()
        {
            FlushChunk();
            if (path is null)
            {
                return;
            }

            parsed.Add(new PatchFile(kind, path, moveTo, chunks.ToArray(), omitTrailingNewline));
            path = null;
            moveTo = null;
            kind = PatchFileKind.Update;
            chunks = [];
            omitTrailingNewline = false;
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                // A blank line inside a hunk is context, whether or not it carries a leading space.
                // It used to be dropped when it was completely empty (rawLine.Length == 0), which
                // silently removed a line from the expected block: the patch then looked for a run
                // of lines that no longer existed in that shape and failed with "expected lines not
                // found" for a hunk the caller had written correctly. Dropping a line is never the
                // safer reading — the only case where a blank line is *not* a patch line is before
                // the first file section, and there is no chunk to extend yet either way.
                current?.Lines.Add(new UnifiedDiffLine(UnifiedDiffLineKind.Context, string.Empty));
                continue;
            }

            if (trimmed == BeginMarker)
            {
                sawBegin = true;
                continue;
            }

            if (trimmed == EndMarker)
            {
                FlushFile();
                sawEnd = true;
                break;
            }

            if (TryTake(trimmed, UpdateMarker, out var updatePath))
            {
                FlushFile();
                kind = PatchFileKind.Update;
                path = NormalizePath(updatePath);
                continue;
            }

            if (TryTake(trimmed, AddMarker, out var addPath))
            {
                FlushFile();
                kind = PatchFileKind.Add;
                path = NormalizePath(addPath);
                continue;
            }

            if (TryTake(trimmed, DeleteMarker, out var deletePath))
            {
                FlushFile();
                kind = PatchFileKind.Delete;
                path = NormalizePath(deletePath);
                continue;
            }

            if (TryTake(trimmed, MoveMarker, out var destination))
            {
                if (path is null || kind != PatchFileKind.Update)
                {
                    error = "*** Move to must follow *** Update File.";
                    return false;
                }

                moveTo = NormalizePath(destination);
                continue;
            }

            if (trimmed == EofMarker)
            {
                current ??= new ChunkBuilder();
                current.EndOfFile = true;
                continue;
            }

            if (trimmed.StartsWith("@@", StringComparison.Ordinal))
            {
                // A standard unified-diff hunk header ("@@ -12,7 +12,9 @@") is a line range, not a
                // text anchor. Reading it as one made the applier search the file for the literal
                // string "-12,7 +12,9", which never exists, so every hunk written in the diff format
                // failed with "Failed to find context". It still has to start a new chunk; it just
                // must not contribute an anchor.
                var anchor = IsLineRangeHeader(trimmed) ? null : ReadAnchor(trimmed);
                // "@@ class Foo" followed directly by "@@ def bar" narrows the search: bar inside Foo.
                if (current is not { Lines.Count: 0, EndOfFile: false })
                {
                    FlushChunk();
                    current = new ChunkBuilder();
                }

                if (anchor is not null)
                {
                    current.Anchors.Add(anchor);
                }

                continue;
            }

            if (trimmed == "\\ No newline at end of file")
            {
                omitTrailingNewline = true;
                continue;
            }

            if (path is null)
            {
                continue;
            }

            if (kind == PatchFileKind.Delete)
            {
                error = $"{path}: delete file does not take hunk lines.";
                return false;
            }

            var prefix = rawLine[0];
            if (prefix is not (' ' or '+' or '-'))
            {
                error = $"Invalid patch line: {trimmed}";
                return false;
            }

            current ??= new ChunkBuilder();
            var text = rawLine.Length == 1 ? string.Empty : rawLine[1..];
            var lineKind = prefix switch
            {
                '+' => UnifiedDiffLineKind.Add,
                '-' => UnifiedDiffLineKind.Remove,
                _ => UnifiedDiffLineKind.Context
            };
            current.Lines.Add(new UnifiedDiffLine(lineKind, text));
        }

        if (!sawBegin)
        {
            error = "Patch is missing *** Begin Patch.";
            return false;
        }

        if (!sawEnd)
        {
            FlushFile();
            error = "Patch is missing *** End Patch.";
            return false;
        }

        if (parsed.Count == 0)
        {
            error = "No file hunks found. Start with *** Begin Patch and *** Update File, *** Add File, or *** Delete File.";
            return false;
        }

        foreach (var file in parsed)
        {
            if (string.IsNullOrWhiteSpace(file.Path))
            {
                error = "Patch file path is empty.";
                return false;
            }

            if (file.Kind == PatchFileKind.Update
                && file.MoveTo is null
                && file.Chunks.Count == 0)
            {
                error = $"{file.Path}: patch has file headers but no changes.";
                return false;
            }

            if (file.Kind == PatchFileKind.Add && file.Chunks.Count == 0)
            {
                error = $"{file.Path}: add file has no lines.";
                return false;
            }
        }

        files = parsed;
        error = null;
        return true;
    }

    /// <summary>
    /// Folds repeated <c>Update File</c> sections for one path into a single entry whose later
    /// sections apply on top of the earlier ones. Without this every section is applied to the
    /// original file and the last write silently discards the others. Any other repeat
    /// (add/delete/move of a path another section touches) is rejected.
    /// </summary>
    public static bool TryMergeSections(
        IReadOnlyList<PatchFile> files,
        out IReadOnlyList<PatchFile> merged,
        out string? error)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var result = new List<PatchFile>(files.Count);
        var indexByPath = new Dictionary<string, int>(comparer);
        var moveTargets = new HashSet<string>(comparer);
        foreach (var file in files)
        {
            if (indexByPath.TryGetValue(file.Path, out var existingIndex))
            {
                var previous = result[existingIndex];
                if (previous is { Kind: PatchFileKind.Update, MoveTo: null }
                    && file is { Kind: PatchFileKind.Update, MoveTo: null, Chunks.Count: > 0 })
                {
                    var appended = file.Chunks
                        .Select((chunk, i) => i == 0 ? chunk with { StartsSection = true } : chunk);
                    result[existingIndex] = previous with
                    {
                        Chunks = previous.Chunks.Concat(appended).ToArray(),
                        OmitTrailingNewline = previous.OmitTrailingNewline || file.OmitTrailingNewline
                    };
                    continue;
                }

                merged = files;
                error = $"'{file.Path}' appears in more than one file section ({Describe(previous)} and {Describe(file)}). "
                    + "Use a single section per file; only repeated *** Update File sections without *** Move to can be combined.";
                return false;
            }

            if (moveTargets.Contains(file.Path)
                || (file.MoveTo is not null && (indexByPath.ContainsKey(file.MoveTo) || moveTargets.Contains(file.MoveTo))))
            {
                merged = files;
                error = $"'{file.MoveTo ?? file.Path}' is used both as a *** Move to destination and by another file section.";
                return false;
            }

            indexByPath[file.Path] = result.Count;
            result.Add(file);
            if (file.MoveTo is not null)
            {
                moveTargets.Add(file.MoveTo);
            }
        }

        merged = result;
        error = null;
        return true;
    }

    private static string Describe(PatchFile file) =>
        file.Kind switch
        {
            PatchFileKind.Add => "Add File",
            PatchFileKind.Delete => "Delete File",
            _ when file.MoveTo is not null => "Update File with Move to",
            _ => "Update File"
        };

    public static PatchFile FromUnified(UnifiedDiffFile file)
    {
        var omit = file.Hunks.Any(hunk => hunk.OmitTrailingNewline);
        if (string.Equals(file.NewPath, "/dev/null", StringComparison.OrdinalIgnoreCase))
        {
            return new PatchFile(PatchFileKind.Delete, file.OldPath ?? file.NewPath, null, [], omit);
        }

        var chunks = file.Hunks.Select(hunk => new PatchChunk(
            Anchor: null,
            hunk.Lines,
            EndOfFile: false,
            SearchStart: Math.Max(0, hunk.OldStart - 1),
            RetryFromBeginning: true)).ToArray();

        if (file.IsNewFile)
        {
            return new PatchFile(PatchFileKind.Add, file.NewPath, null, chunks, omit);
        }

        var oldPath = file.OldPath ?? file.NewPath;
        var moved = !string.Equals(oldPath, file.NewPath, StringComparison.OrdinalIgnoreCase);
        return new PatchFile(
            PatchFileKind.Update,
            moved ? oldPath : file.NewPath,
            moved ? file.NewPath : null,
            chunks,
            omit);
    }

    private static bool TryTake(string trimmed, string marker, out string rest)
    {
        if (!trimmed.StartsWith(marker, StringComparison.Ordinal))
        {
            rest = string.Empty;
            return false;
        }

        rest = trimmed[marker.Length..].Trim().Trim('"');
        return true;
    }

    private static string? ReadAnchor(string trimmed)
    {
        if (trimmed.Length <= 2)
        {
            return null;
        }

        var rest = trimmed[2..].TrimStart();
        return rest.Length == 0 ? null : rest;
    }

    /// <summary>
    /// True for a unified-diff hunk header, whose body starts with a line range such as
    /// <c>-12,7 +12,9 @@</c> or <c>-1 +1 @@</c>. Those numbers describe where the hunk sits in the old
    /// and new file; they name no text, so treating them as an anchor sends the applier looking for
    /// a line that reads "-12,7 +12,9" and fails every time.
    /// </summary>
    private static bool IsLineRangeHeader(string trimmed)
    {
        var rest = trimmed[2..].TrimStart();
        if (rest.Length < 2 || rest[0] != '-')
        {
            return false;
        }

        // Require at least one digit after the '-': "@@ - not a range" stays a text anchor.
        var index = 1;
        var digits = 0;
        while (index < rest.Length && char.IsAsciiDigit(rest[index]))
        {
            index++;
            digits++;
        }

        return digits > 0;
    }

    private static string NormalizePath(string path) =>
        path.Replace('\\', '/').Trim();

    private sealed class ChunkBuilder
    {
        public List<string> Anchors { get; } = [];

        public List<UnifiedDiffLine> Lines { get; } = [];

        public bool EndOfFile { get; set; }
    }
}
