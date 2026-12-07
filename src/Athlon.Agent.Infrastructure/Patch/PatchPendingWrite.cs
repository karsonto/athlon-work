namespace Athlon.Agent.Infrastructure.Patch;

internal enum PatchPendingKind
{
    Write,
    Delete,
    Move
}

/// <param name="Encoding">Encoding to write <paramref name="ToWrite"/> with; null means UTF-8 without BOM.</param>
/// <param name="OriginalBytes">Exact bytes of the source file, restored on rollback.</param>
internal sealed record PatchPendingWrite(
    string RelativePath,
    string FullPath,
    string? Original,
    string? ToWrite,
    PatchPendingKind Kind = PatchPendingKind.Write,
    string? SourceFull = null,
    TextFileEncoding? Encoding = null,
    byte[]? OriginalBytes = null);
