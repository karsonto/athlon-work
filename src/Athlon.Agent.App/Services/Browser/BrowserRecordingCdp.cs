using System.Text.Json;

namespace Athlon.Agent.App.Services.Browser;

/// <summary>CDP helpers for recording iframe targets without a live WebView.</summary>
internal static class BrowserRecordingCdp
{
    public const string BindingName = "athlonRecord";
    public const string IsolatedWorld = "athlon-record";
    public const string AutoAttachJson =
        """{"autoAttach":true,"waitForDebuggerOnStart":false,"flatten":true}""";

    public static string NetworkKey(string? sessionId, string requestId) =>
        string.IsNullOrEmpty(sessionId) ? requestId : sessionId + ":" + requestId;

    public static bool IsChildTarget(string? targetType) =>
        string.Equals(targetType, "iframe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(targetType, "page", StringComparison.OrdinalIgnoreCase);

    public static bool ShouldSkipParentFrameEvent(string? sessionId, string? frameId, ISet<string> oopifFrameIds) =>
        string.IsNullOrEmpty(sessionId)
        && !string.IsNullOrEmpty(frameId)
        && oopifFrameIds.Contains(frameId);

    public static string ActionDedupKey(
        long timestampMs,
        string? action,
        string? url,
        string? selector,
        string? value) =>
        timestampMs + "|" + (action ?? "") + "|" + (url ?? "") + "|" + (selector ?? "") + "|" + (value ?? "");

    public static bool TryReadAttachedTarget(
        string json,
        out string sessionId,
        out string targetId,
        out string targetType,
        out string? targetUrl,
        out bool waitingForDebugger)
    {
        sessionId = "";
        targetId = "";
        targetType = "";
        targetUrl = null;
        waitingForDebugger = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            sessionId = GetString(root, "sessionId") ?? "";
            waitingForDebugger = root.TryGetProperty("waitingForDebugger", out var wait)
                && wait.ValueKind == JsonValueKind.True;
            if (!root.TryGetProperty("targetInfo", out var info) || info.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            targetId = GetString(info, "targetId") ?? "";
            targetType = GetString(info, "type") ?? "";
            targetUrl = GetString(info, "url");
            return sessionId.Length > 0 && targetId.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string? ReadFrameId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return GetString(doc.RootElement, "frameId");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? ReadDocumentUrl(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return GetString(doc.RootElement, "documentURL");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
