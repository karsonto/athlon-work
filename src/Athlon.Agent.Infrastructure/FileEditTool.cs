using System.Text;
using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure;

public sealed class FileEditTool(WorkspaceGuard guard, AuditLogService audit) : IAgentTool, ILocalWorkspaceTool
{
    /// <summary>Maximum file size in bytes for file_edit. Larger files should use apply_patch.</summary>
    public const long MaxFileEditBytes = 512 * 1024;

    public ToolDefinition Definition { get; } = new(
        "file_edit",
        ToolDescriptions.FileEdit(MaxFileEditBytes),
        ToolSchema.Object()
            .String("path", ToolPathDescriptions.WorkspaceRelativePath, required: true, minLength: 1)
            .String("old_text", ToolDescriptions.FileEditOldTextParameter, required: true, minLength: 1)
            .String("new_text", ToolDescriptions.FileEditNewTextParameter, required: true)
            .Boolean("replace_all", ToolDescriptions.FileEditReplaceAllParameter, defaultValue: false)
            .Build(),
        RequiresApproval: true);

    public async Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (!WorkspaceToolHelper.TryResolveNormalizedPath(invocation, guard, out var fullPath, out var error))
        {
            return error;
        }

        if (!ToolArguments.TryGetRequired(invocation, "old_text", out var oldText, out error))
        {
            return error;
        }

        if (!TryGetNewText(invocation, out var newText, out error))
        {
            return error;
        }

        var displayPath = ToolPathNormalizer.ForModel(invocation.Arguments.GetString(ToolPathNormalizer.PathArgumentName) ?? fullPath);
        if (!File.Exists(fullPath))
        {
            return ToolResult.Failure(
                "File not found",
                $"'{displayPath}' does not exist. file_edit only changes existing files; use file_write to create one.");
        }

        if (!WorkspaceToolHelper.TryResolveWriteTarget(guard, fullPath, displayPath, out var writePath, out var linkError))
        {
            return linkError;
        }

        // Threshold check: large files should use apply_patch instead
        var fileInfo = new FileInfo(writePath);
        if (fileInfo.Length > MaxFileEditBytes)
        {
            return ToolResult.Failure(
                "File too large for file_edit",
                $"File '{displayPath}' is {fileInfo.Length:N0} bytes, exceeding the {MaxFileEditBytes / 1024} KiB file_edit threshold. "
                    + "Use apply_patch instead.");
        }

        TextFileContent file;
        try
        {
            var (decoded, decodeError) = await TextFileCodec.ReadAsync(writePath, cancellationToken);
            if (decoded is null)
            {
                return ToolResult.Failure("Unsupported file encoding", $"'{displayPath}': {decodeError}");
            }

            file = decoded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolResult.Failure("Read failed", $"Could not read '{displayPath}': {ex.Message}");
        }

        var content = file.Text;

        var replaceAll = invocation.Arguments.GetBoolean("replace_all");

        var match = FileEditMatcher.TryMatch(content, oldText, replaceAll);
        switch (match.Status)
        {
            case FileEditMatchStatus.NotFound:
                return ToolResult.Failure("Text not found", FileEditMatcher.BuildNotFoundMessage(content, oldText));
            case FileEditMatchStatus.NotUnique:
                return ToolResult.Failure(
                    "Text is not unique",
                    FileEditMatcher.BuildNotUniqueMessage(content, match.MatchedOldText, match.Occurrences));
        }

        var effectiveNewText = FileEditMatcher.ResolveNewText(content, newText, match);
        var updated = FileEditMatcher.ApplyMatchedEdit(content, match, newText, replaceAll);

        try
        {
            var bytes = file.Encoding.GetBytes(updated);
            await AtomicFile.WriteAllBytesAsync(writePath, bytes, cancellationToken);
            var readBack = await File.ReadAllBytesAsync(writePath, cancellationToken);
            if (!readBack.AsSpan().SequenceEqual(bytes))
            {
                await AtomicFile.WriteAllBytesAsync(writePath, file.Bytes, CancellationToken.None);
                return ToolResult.Failure(
                    "Write failed",
                    $"{displayPath}: written content did not match the edit.");
            }
        }
        catch (EncoderFallbackException)
        {
            return ToolResult.Failure(
                "Invalid new_text",
                $"'{displayPath}': new_text contains characters that cannot be encoded as {file.Encoding.Name}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolResult.Failure("Write failed", $"Failed to write '{displayPath}': {ex.Message}");
        }

        await WorkspaceToolHelper.AuditAsync(
            audit,
            "file_edit",
            new
            {
                path = WorkspaceToolHelper.ToAuditPath(guard, fullPath),
                oldChars = match.MatchedOldText.Length,
                newChars = effectiveNewText.Length,
                occurrences = replaceAll ? match.Occurrences : 1,
                normalized = match.Kind != OldTextCandidateKind.Exact,
                nonstandardEol = TextLineEndings.IsNonstandard(content)
            },
            cancellationToken);

        // Generate diff for display
        var relativePath = Path.GetRelativePath(guard.Normalize("."), fullPath)
            .Replace('\\', '/');
        var diff = UnifiedDiffGenerator.Generate(content, updated, relativePath);

        var replacementCount = replaceAll ? match.Occurrences : 1;
        var summary = effectiveNewText.Length == 0
            ? $"Deleted text in {Path.GetFileName(fullPath)} ({replacementCount} replacement(s))"
            : $"Edited {Path.GetFileName(fullPath)} ({replacementCount} replacement(s))";
        return ToolResult.Success(summary, diff);
    }

    private static bool TryGetNewText(ToolInvocation invocation, out string newText, out ToolResult error)
    {
        if (!invocation.Arguments.TryGetString("new_text", out newText!))
        {
            newText = string.Empty;
            error = ToolResult.Failure(
                "Missing argument",
                "file_edit requires `new_text`. Pass \"\" (empty string) to delete the matched text.");
            return false;
        }

        newText ??= string.Empty;
        error = ToolResult.Success("OK");
        return true;
    }
}
