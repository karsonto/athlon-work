namespace Athlon.Agent.Infrastructure;

public static class AtomicFile
{
    public static Task WriteAllTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
        FileIoRetry.RunAsync(
            () => WriteCoreAsync(path, temp => File.WriteAllTextAsync(temp, content, cancellationToken), cancellationToken),
            cancellationToken);

    public static Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default) =>
        FileIoRetry.RunAsync(
            () => WriteCoreAsync(path, temp => File.WriteAllBytesAsync(temp, bytes, cancellationToken), cancellationToken),
            cancellationToken);

    private static async Task WriteCoreAsync(string path, Func<string, Task> writeTemp, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // A fixed "<path>.tmp" name overwrites a real sibling the caller did not ask to touch.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await writeTemp(temp).ConfigureAwait(false);
            ReplaceKeepingMetadata(temp, path);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// Swaps the temp file in. A rename alone resets the destination's permissions (Unix mode,
    /// Windows ACL and attributes), so an executable script would lose its x bit.
    /// </summary>
    private static void ReplaceKeepingMetadata(string temp, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(temp, path);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (PlatformNotSupportedException)
            {
            }
        }
        else
        {
            try
            {
                File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
