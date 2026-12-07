using Athlon.Agent.Core;

namespace Athlon.Agent.Infrastructure.Patch;

internal sealed class LocalPatchFileApplier : IPatchFileApplier
{
    public static LocalPatchFileApplier Instance { get; } = new();

    public async Task<PatchFileApplyStepResult> ApplyDeleteAsync(
        PatchFile file,
        PatchFileApplyEnvironment environment,
        CancellationToken cancellationToken)
    {
        var relativePath = environment.RelativePath;
        var fullPath = environment.FullPath;
        if (!File.Exists(fullPath))
        {
            return PatchFileApplyStepResult.AlreadyApplied();
        }

        // Deletion keeps the raw bytes for rollback, so binary files can be deleted too.
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
        return PatchFileApplyStepResult.WithPending(
            new PatchPendingWrite(relativePath, fullPath, null, null, PatchPendingKind.Delete, OriginalBytes: bytes));
    }

    public async Task<PatchFileApplyStepResult> ApplyAddAsync(
        PatchFile file,
        PatchFileApplyEnvironment environment,
        CancellationToken cancellationToken)
    {
        var relativePath = environment.RelativePath;
        var fullPath = environment.FullPath;
        var diagnostics = environment.Diagnostics;
        if (File.Exists(fullPath))
        {
            var message = $"Cannot create file that already exists: {relativePath}. Use *** Update File, or file_write to replace it.";
            diagnostics.Fail("exists", message, relativePath);
            return PatchFileApplyStepResult.Fail(ToolResult.Failure("File exists", message));
        }

        return await ApplyContentPatchAsync(file, environment, source: null, cancellationToken);
    }

    public async Task<PatchFileApplyStepResult> ApplyUpdateAsync(
        PatchFile file,
        PatchFileApplyEnvironment environment,
        CancellationToken cancellationToken)
    {
        var relativePath = environment.RelativePath;
        var fullPath = environment.FullPath;
        var diagnostics = environment.Diagnostics;
        if (!File.Exists(fullPath))
        {
            var message = $"Cannot patch missing file: {relativePath}. Use *** Add File to create it.";
            diagnostics.Fail("missing_file", message, relativePath);
            return PatchFileApplyStepResult.Fail(ToolResult.Failure("File not found", message));
        }

        var (source, decodeError) = await TextFileCodec.ReadAsync(fullPath, cancellationToken);
        if (source is null)
        {
            var message = $"{relativePath}: {decodeError}";
            diagnostics.Fail("encoding", message, relativePath);
            return PatchFileApplyStepResult.Fail(ToolResult.Failure("Unsupported file encoding", message));
        }

        return await ApplyContentPatchAsync(file, environment, source, cancellationToken);
    }

    private static Task<PatchFileApplyStepResult> ApplyContentPatchAsync(
        PatchFile file,
        PatchFileApplyEnvironment environment,
        TextFileContent? source,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var relativePath = environment.RelativePath;
        var fullPath = environment.FullPath;
        var moveFull = environment.MoveFullPath;
        var diagnostics = environment.Diagnostics;
        var sourceText = source?.Text ?? string.Empty;

        var applied = PatchApplier.Apply(sourceText, file);
        if (!applied.Succeeded)
        {
            var message = TextLineEndings.WithNonstandardEolHint($"{relativePath}: {applied.Error}", sourceText);
            diagnostics.Fail("hunk_mismatch", message, relativePath);
            return Task.FromResult(PatchFileApplyStepResult.Fail(ToolResult.Failure("Patch failed", message)));
        }

        if (file.MoveTo is not null)
        {
            var movedText = applied.Status == PatchApplyStatus.Changed ? applied.TextForDisk : sourceText;
            return Task.FromResult(PatchFileApplyStepResult.WithPending(
                new PatchPendingWrite(
                    file.MoveTo,
                    moveFull!,
                    sourceText,
                    movedText,
                    PatchPendingKind.Move,
                    SourceFull: fullPath,
                    Encoding: source?.Encoding,
                    OriginalBytes: source?.Bytes)));
        }

        if (applied.Status == PatchApplyStatus.AlreadyApplied)
        {
            return Task.FromResult(PatchFileApplyStepResult.AlreadyApplied());
        }

        if (applied.Status == PatchApplyStatus.Unchanged)
        {
            return Task.FromResult(PatchFileApplyStepResult.Unchanged());
        }

        return Task.FromResult(PatchFileApplyStepResult.WithPending(
            new PatchPendingWrite(
                relativePath,
                fullPath,
                source?.Text,
                applied.TextForDisk,
                Encoding: source?.Encoding,
                OriginalBytes: source?.Bytes)));
    }
}
