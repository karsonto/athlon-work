using System.IO;
using System.Text.RegularExpressions;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Rewrites report citations of the form <c>screenshot:browser-frame-….png</c> into the
/// attachment's data URL. Any other address is left unchanged.
/// </summary>
internal static partial class BrowserScreenshotMarkdown
{
    [GeneratedRegex(@"\(screenshot:([^)\s]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex ScreenshotReference();

    /// <summary>
    /// Image targets the model writes instead of the canonical <c>(screenshot:name)</c>: a space after
    /// the scheme, angle brackets, a title, a bare file name, or the absolute <c>screenshot_path</c>.
    /// Only the browser-frame file name is kept, so a path never reaches the rendered HTML. Plain
    /// links and http(s) images are left alone.
    /// </summary>
    [GeneratedRegex(
        @"(?<=!\[[^\]\r\n]*)\]\(\s*<?\s*(?:screenshot:\s*)?(?!https?:)(?:(?:file:/*)?[^()\s<>""]*[\\/])?(browser-frame-[A-Za-z0-9_-]+\.(?:png|jpe?g|webp|gif))\s*>?(?:\s+(?:""[^""]*""|'[^']*'))?\s*\)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LooseScreenshotReference();

    public static void Collect(IReadOnlyList<ImageAttachment>? images, List<ImageAttachment> destination)
    {
        if (images is not { Count: > 0 })
        {
            return;
        }

        foreach (var image in images)
        {
            if (!image.FileName.StartsWith(BrowserFrameFiles.Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (destination.Any(existing =>
                    string.Equals(existing.FileName, image.FileName, StringComparison.Ordinal)))
            {
                continue;
            }

            destination.Add(image);
        }
    }

    /// <summary>Rewrites loose browser-frame image targets to <c>(screenshot:name)</c>.</summary>
    public static string Normalize(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)
            || markdown.IndexOf(BrowserFrameFiles.Prefix, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return markdown ?? string.Empty;
        }

        return LooseScreenshotReference().Replace(
            markdown,
            match => "](screenshot:" + match.Groups[1].Value + ")");
    }

    public static string Rewrite(string? markdown, IReadOnlyList<ImageAttachment>? images)
    {
        if (string.IsNullOrEmpty(markdown) || images is not { Count: > 0 })
        {
            return markdown ?? string.Empty;
        }

        return ScreenshotReference().Replace(Normalize(markdown), match =>
        {
            var name = match.Groups[1].Value;
            if (!name.StartsWith(BrowserFrameFiles.Prefix, StringComparison.Ordinal))
            {
                return match.Value;
            }

            var image = images.FirstOrDefault(item =>
                string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase));
            if (image is null)
            {
                return match.Value;
            }

            var url = TryResolveDataUrl(image);
            return string.IsNullOrWhiteSpace(url) ? match.Value : "(" + url + ")";
        });
    }

    /// <summary>
    /// Browser frames are saved with only a local path, so the data URL is read from disk.
    /// The file can be pruned between the existence check and the read.
    /// </summary>
    private static string? TryResolveDataUrl(ImageAttachment image)
    {
        try
        {
            return ImageAttachmentDataUrlResolver.ResolveDataUrl(image)?.Trim();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
