namespace Athlon.Agent.Core.ComputerUse;

/// <summary>One element rectangle recovered from a serialized observation tree.</summary>
public readonly record struct ComputerUseElementHit(
    string ElementId,
    int Left,
    int Top,
    int Width,
    int Height,
    int Depth)
{
    public long Area => (long)Width * Height;

    public bool Contains(int x, int y) =>
        x >= Left && y >= Top && x < Left + Width && y < Top + Height;
}

/// <summary>
/// Finds the accessibility element under a screenshot pixel, so a failed coordinate click can be
/// retried through the element instead of reissued with the same numbers.
///
/// <para>
/// This is the downgrade path, not a nicety. Session logs show a run whose coordinate clicks kept
/// being refused as <c>stale_frame</c>; it retried the identical pixel position eight times because
/// nothing connected the point to a control. Recovering the element turns the retry into a different
/// channel — one that does not depend on the picture's geometry at all.
/// </para>
/// </summary>
public static class ComputerUseElementHitTest
{
    /// <summary>Depth cap for the ubiquity filter; deeper matches are still usable but less specific.</summary>
    private const int MaxReportedDepth = 64;

    /// <summary>
    /// Parses one node per line of a serialized UI tree, keeping only nodes whose
    /// <c>image_bounds</c> contains the point.
    ///
    /// The smallest matching rectangle wins: a click at a pixel usually lands inside a stack of
    /// containers (window → pane → document → control), and only the innermost one is the control the
    /// caller meant. Parsing is tolerant by design — a malformed or partial node is skipped rather
    /// than failing the whole lookup, because this runs on a recovery path where an exception would
    /// replace a useful hint with a crash.
    /// </summary>
    public static ComputerUseElementHit? FindAt(string? uiTreeJson, int imageX, int imageY)
    {
        if (string.IsNullOrWhiteSpace(uiTreeJson))
        {
            return null;
        }

        ComputerUseElementHit? best = null;
        foreach (var line in uiTreeJson.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] != '{')
            {
                continue;
            }

            var hit = ParseNode(trimmed, imageX, imageY);
            if (hit is not { } candidate)
            {
                continue;
            }

            if (best is null
                || candidate.Area < best.Value.Area
                || (candidate.Area == best.Value.Area && candidate.Depth > best.Value.Depth))
            {
                best = candidate;
            }
        }

        return best;
    }

    private static ComputerUseElementHit? ParseNode(string line, int x, int y)
    {
        var elementId = ReadString(line, "\"element_id\":\"");
        if (string.IsNullOrEmpty(elementId))
        {
            return null;
        }

        var imageBounds = ReadImageBounds(line);
        if (imageBounds is not { } bounds)
        {
            return null;
        }

        var hit = new ComputerUseElementHit(
            elementId,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            Math.Min(ReadInt(line, "\"depth\":") ?? 0, MaxReportedDepth));

        return hit.Width > 0 && hit.Height > 0 && hit.Contains(x, y) ? hit : null;
    }

    /// <summary>
    /// Reads the <c>image_bounds</c> object. Only that one is used: <c>bounds</c> is in physical
    /// desktop pixels, and the caller's coordinates are screenshot pixels, so mixing the two is how a
    /// click lands in the wrong place after a DPI or downscale change.
    /// </summary>
    private static (int Left, int Top, int Width, int Height)? ReadImageBounds(string line)
    {
        var start = line.IndexOf("\"image_bounds\":{", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var bodyStart = start + "\"image_bounds\":{".Length;
        var end = line.IndexOf('}', bodyStart);
        if (end < 0)
        {
            return null;
        }

        var body = line[bodyStart..end];
        var left = ReadInt(body, "\"x\":");
        var top = ReadInt(body, "\"y\":");
        var width = ReadInt(body, "\"width\":");
        var height = ReadInt(body, "\"height\":");
        if (left is not int l || top is not int t || width is not int w || height is not int h)
        {
            return null;
        }

        return (l, t, w, h);
    }

    private static string? ReadString(string line, string marker)
    {
        var start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var valueStart = start + marker.Length;
        var end = line.IndexOf('"', valueStart);
        return end > valueStart ? line[valueStart..end] : null;
    }

    private static int? ReadInt(string line, string marker)
    {
        var start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var valueStart = start + marker.Length;
        var end = valueStart;
        while (end < line.Length && (char.IsDigit(line[end]) || line[end] == '-'))
        {
            end++;
        }

        return end > valueStart && int.TryParse(line[valueStart..end], out var value) ? value : null;
    }
}
