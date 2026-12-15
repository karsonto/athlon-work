using System.Text.Json;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Shared JSON parameter helpers for WebView bridge handlers.</summary>
internal static class JsonElementParams
{
    public static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p
            || !p.TryGetProperty(name, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => el.GetRawText(),
            _ => null
        };
    }

    public static bool TryGetString(JsonElement? parameters, string name, out string value)
    {
        var raw = GetString(parameters, name);
        if (raw is null)
        {
            value = string.Empty;
            return false;
        }

        value = raw;
        return true;
    }

    public static bool TryGetString(JsonElement parameters, string name, out string value) =>
        TryGetString((JsonElement?)parameters, name, out value);

    public static bool TryGetBool(JsonElement? parameters, string name, out bool value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    public static bool TryGetBool(JsonElement parameters, string name, out bool value) =>
        TryGetBool((JsonElement?)parameters, name, out value);

    public static int? GetInt32(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.TryGetInt32(out var val))
        {
            return val;
        }

        return null;
    }

    public static double? GetDouble(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.TryGetDouble(out var val))
        {
            return val;
        }

        return null;
    }

    public static List<string> GetStringArray(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p
            || !p.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return el.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Cast<string>()
            .ToList();
    }
}
