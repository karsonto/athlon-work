using System.Text.Json;

namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Identity of one accessibility node, taken from the snapshot the model is acting on.
///
/// The accessible name is the label (title, description, automation id as published in the tree).
/// The control's current value is deliberately absent: typing into a field must not make that field
/// look like a different target.
/// </summary>
public readonly record struct ComputerUseElementIdentity(
    string Role,
    string Name,
    int X,
    int Y,
    int Width,
    int Height,
    bool HasBounds);

/// <summary>
/// Rejects an element action when the live control is no longer the one the snapshot named.
///
/// Compared before the action, not after: a click that lands on whatever now occupies the old
/// rectangle is the failure this exists to stop. Role, label and each edge of the bounds are
/// checked. A shift larger than <see cref="DefaultTolerancePx"/> is a different place.
/// </summary>
public static class ComputerUseElementDrift
{
    public const int DefaultTolerancePx = 1;

    public static IReadOnlyDictionary<string, ComputerUseElementIdentity> Index(string? uiTreeJson)
    {
        var indexed = new Dictionary<string, ComputerUseElementIdentity>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(uiTreeJson))
        {
            return indexed;
        }

        try
        {
            using var document = JsonDocument.Parse(uiTreeJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return indexed;
            }

            foreach (var node in document.RootElement.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object
                    || !node.TryGetProperty("element_id", out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || idElement.GetString() is not { Length: > 0 } id)
                {
                    continue;
                }

                var role = ReadString(node, "control_type");
                var name = ReadString(node, "name");
                if (node.TryGetProperty("bounds", out var bounds)
                    && bounds.ValueKind == JsonValueKind.Object
                    && TryInt(bounds, "x", out var x)
                    && TryInt(bounds, "y", out var y)
                    && TryInt(bounds, "width", out var width)
                    && TryInt(bounds, "height", out var height)
                    && width > 0
                    && height > 0)
                {
                    indexed[id] = new ComputerUseElementIdentity(role, name, x, y, width, height, true);
                }
                else
                {
                    indexed[id] = new ComputerUseElementIdentity(role, name, 0, 0, 0, 0, false);
                }
            }
        }
        catch (JsonException)
        {
            return indexed;
        }

        return indexed;
    }

    /// <summary>
    /// Why <paramref name="actual"/> is not the element <paramref name="expected"/> named, or null
    /// when it is still the same control.
    /// </summary>
    public static string? Changed(
        ComputerUseElementIdentity expected,
        ComputerUseElementIdentity? actual,
        int tolerancePx = DefaultTolerancePx)
    {
        if (actual is not ComputerUseElementIdentity now)
        {
            return "element gone";
        }

        if (!string.Equals(expected.Role, now.Role, StringComparison.Ordinal))
        {
            return "role changed";
        }

        if (!string.Equals(expected.Name, now.Name, StringComparison.Ordinal))
        {
            return "label changed";
        }

        if (!expected.HasBounds || !now.HasBounds)
        {
            return "frame unknown";
        }

        if (Math.Abs(expected.X - now.X) > tolerancePx
            || Math.Abs(expected.Y - now.Y) > tolerancePx
            || Math.Abs(expected.Width - now.Width) > tolerancePx
            || Math.Abs(expected.Height - now.Height) > tolerancePx)
        {
            return "frame changed";
        }

        return null;
    }

    private static string ReadString(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool TryInt(JsonElement node, string name, out int number)
    {
        number = 0;
        return node.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out number);
    }
}
