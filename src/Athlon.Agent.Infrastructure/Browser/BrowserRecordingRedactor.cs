using System.Text.Json;
using System.Text.Json.Nodes;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

/// <summary>Masks secrets before recording details are shown to the model.</summary>
public static class BrowserRecordingRedactor
{
    public const string Mask = "***";

    private static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "authorization",
        "cookie",
        "set-cookie",
        "x-api-key",
        "x-auth-token",
        "proxy-authorization"
    };

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "passwd",
        "pwd",
        "secret",
        "token",
        "access_token",
        "refresh_token",
        "authorization",
        "cookie",
        "api_key",
        "apikey"
    };

    public static IReadOnlyDictionary<string, string> RedactHeaders(IReadOnlyDictionary<string, string> headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in headers)
        {
            result[key] = SensitiveHeaders.Contains(key) ? Mask : value;
        }

        return result;
    }

    public static string? RedactBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return body;
        }

        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                var node = JsonNode.Parse(body);
                RedactNode(node);
                return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) ?? body;
            }
            catch (JsonException)
            {
                return body;
            }
        }

        return body;
    }

    public static BrowserNetworkEntryDetail Redact(BrowserNetworkEntryDetail detail) =>
        detail with
        {
            RequestHeaders = RedactHeaders(detail.RequestHeaders),
            ResponseHeaders = RedactHeaders(detail.ResponseHeaders),
            RequestBody = RedactBody(detail.RequestBody),
            ResponseBody = detail.ResponseBodyIsBase64 ? detail.ResponseBody : RedactBody(detail.ResponseBody)
        };

    public static BrowserRecordingStep Redact(BrowserRecordingStep step) =>
        string.Equals(step.Action, "type", StringComparison.OrdinalIgnoreCase)
        && LooksSecretField(step)
            ? step with { Value = Mask }
            : step;

    private static bool LooksSecretField(BrowserRecordingStep step) =>
        ContainsSecretToken(step.Name) || ContainsSecretToken(step.Selector) || ContainsSecretToken(step.Role);

    private static bool ContainsSecretToken(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value.Contains("password", StringComparison.OrdinalIgnoreCase)
            || value.Contains("passwd", StringComparison.OrdinalIgnoreCase));

    private static void RedactNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToArray())
                {
                    if (SensitiveKeys.Contains(key))
                    {
                        obj[key] = Mask;
                    }
                    else
                    {
                        RedactNode(obj[key]);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    RedactNode(item);
                }

                break;
        }
    }
}
