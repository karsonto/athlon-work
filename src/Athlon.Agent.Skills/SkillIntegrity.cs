using System.Text;

namespace Athlon.Agent.Skills;

/// <summary>
/// Checks a skill directory against a canonical manifest before it can enter the prompt.
/// </summary>
public static class SkillIntegrity
{
    /// <summary>
    /// Local-only paths ignored during admission and signing so they do not break catalog
    /// integrity checks: <c>.env</c> / <c>.env.*</c>, and anything under <c>__pycache__</c>.
    /// </summary>
    public static bool IsAdmissionIgnoredPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/');
        var name = Path.GetFileName(normalized);
        if (string.Equals(name, ".env", StringComparison.Ordinal)
            || name.StartsWith(".env.", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(segment, "__pycache__", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<SkillManifest.FileEntry> FilterAdmissionFiles(
        IEnumerable<SkillManifest.FileEntry> files) =>
        files.Where(static file => !IsAdmissionIgnoredPath(file.Path)).ToArray();

    public static bool TryVerify(string skillDirectory, string manifestText, long anchorCommitSeq, string expectedSkillId, out string error)
    {
        error = "";
        if (!SkillManifest.TryParse(manifestText, out var manifest) || manifest is null)
        {
            error = "manifest is invalid";
            return false;
        }

        if (!string.Equals(manifest.SkillId, expectedSkillId, StringComparison.Ordinal))
        {
            error = "manifest skillId does not match the skill";
            return false;
        }

        if (manifest.CommitSeq < 1 || (anchorCommitSeq > 0 && manifest.CommitSeq < anchorCommitSeq))
        {
            error = "commitSeq is older than the anchored version";
            return false;
        }

        try
        {
            var expected = FilterAdmissionFiles(manifest.Files);
            // User-added local files are allowed; only paths listed in the manifest must match.
            var expectedPaths = new HashSet<string>(
                expected.Select(static file => file.Path),
                StringComparer.Ordinal);
            var onDiskListed = ListFiles(skillDirectory)
                .Where(file => expectedPaths.Contains(file.Path))
                .ToArray();
            var canonicalDisk = SkillManifest.Canonical(manifest.SkillId, manifest.CommitSeq, onDiskListed);
            var canonicalExpected = SkillManifest.Canonical(manifest.SkillId, manifest.CommitSeq, expected);
            if (!string.Equals(canonicalDisk, canonicalExpected, StringComparison.Ordinal))
            {
                error = "skill files do not match the manifest";
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }

        return true;
    }

    public static IReadOnlyList<SkillManifest.FileEntry> ListFiles(string skillDirectory)
    {
        var root = Path.GetFullPath(skillDirectory);
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var entries = new List<SkillManifest.FileEntry>();
        if (!Directory.Exists(root))
        {
            return entries;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("skill file escapes its directory");
            }

            var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (IsAdmissionIgnoredPath(relative))
            {
                continue;
            }

            SkillManifest.ValidateRelativePath(relative);
            var info = new FileInfo(full);
            entries.Add(new SkillManifest.FileEntry(relative, info.Length, SkillManifest.Sha256File(full)));
        }

        return entries;
    }

    public static string ReadUtf8(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        return Encoding.UTF8.GetString(bytes);
    }
}
