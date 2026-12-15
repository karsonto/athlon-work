using System.Collections.Generic;

namespace Athlon.Agent.Infrastructure.Chat;

/// <summary>
/// Maps Athlon's UI reasoning effort (off/low/high/max) onto provider-specific
/// chat-completion fields for DeepSeek and Qwen (including SGLang deployments
/// that expose an alias model name such as <c>athlon-coder</c>).
/// </summary>
public static class ReasoningEffortMapper
{
    public const string Off = "off";
    public const string Low = "low";
    public const string High = "high";
    public const string Max = "max";

    public static string Normalize(string? effort)
    {
        if (string.IsNullOrWhiteSpace(effort))
        {
            return High;
        }

        return effort.Trim().ToLowerInvariant() switch
        {
            "off" or "none" or "disabled" => Off,
            "low" or "minimal" => Low,
            "max" or "xhigh" or "ultra" => Max,
            "medium" or "high" => High,
            _ => High
        };
    }

    /// <summary>
    /// True when we should attach thinking fields. Alias gateway names (e.g. athlon-coder)
    /// count as supported; only known frontier cloud ids that reject extra fields are skipped.
    /// </summary>
    public static bool SupportsModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return false;
        }

        if (IsDeepSeek(modelName) || IsQwen(modelName))
        {
            return true;
        }

        return !IsFrontierCloudModel(modelName);
    }

    public static void Apply(Dictionary<string, object?> payload, string? modelName, string? effort)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!SupportsModel(modelName))
        {
            return;
        }

        var normalized = Normalize(effort);
        if (IsDeepSeek(modelName))
        {
            ApplyDeepSeek(payload, normalized);
            return;
        }

        if (IsQwen(modelName))
        {
            ApplyQwen(payload, normalized);
            return;
        }

        // SGLang / gateway alias (athlon-coder, etc.): backend may be DeepSeek or Qwen.
        ApplySglangCompatible(payload, normalized);
    }

    private static void ApplyDeepSeek(Dictionary<string, object?> payload, string effort)
    {
        if (effort == Off)
        {
            payload["thinking"] = new Dictionary<string, object?> { ["type"] = "disabled" };
            payload["reasoning_effort"] = "none";
            return;
        }

        payload["thinking"] = new Dictionary<string, object?> { ["type"] = "enabled" };
        payload["reasoning_effort"] = effort; // low | high | max
    }

    private static void ApplyQwen(Dictionary<string, object?> payload, string effort)
    {
        if (effort == Off)
        {
            payload["enable_thinking"] = false;
            payload["chat_template_kwargs"] = new Dictionary<string, object?>
            {
                ["enable_thinking"] = false
            };
            return;
        }

        // Qwen3.8 native levels: low / medium / xhigh (no separate "high").
        var qwenEffort = ToQwenEffort(effort);

        payload["enable_thinking"] = true;
        payload["reasoning_effort"] = qwenEffort;
        // SGLang reads these through the chat template; DashScope-style endpoints also
        // accept the top-level enable_thinking / reasoning_effort fields above.
        payload["chat_template_kwargs"] = new Dictionary<string, object?>
        {
            ["enable_thinking"] = true,
            ["reasoning_effort"] = qwenEffort
        };
    }

    /// <summary>
    /// Dual payload for aliased SGLang models: DeepSeek reads <c>thinking</c> + top-level
    /// <c>reasoning_effort</c>; Qwen reads <c>enable_thinking</c> + chat_template_kwargs.
    /// </summary>
    private static void ApplySglangCompatible(Dictionary<string, object?> payload, string effort)
    {
        if (effort == Off)
        {
            payload["thinking"] = new Dictionary<string, object?> { ["type"] = "disabled" };
            payload["reasoning_effort"] = "none";
            payload["enable_thinking"] = false;
            payload["chat_template_kwargs"] = new Dictionary<string, object?>
            {
                ["enable_thinking"] = false
            };
            return;
        }

        var qwenEffort = ToQwenEffort(effort);
        payload["thinking"] = new Dictionary<string, object?> { ["type"] = "enabled" };
        // Top-level keeps DeepSeek values (low|high|max); Qwen effort lives in kwargs.
        payload["reasoning_effort"] = effort;
        payload["enable_thinking"] = true;
        payload["chat_template_kwargs"] = new Dictionary<string, object?>
        {
            ["enable_thinking"] = true,
            ["reasoning_effort"] = qwenEffort
        };
    }

    private static string ToQwenEffort(string effort) =>
        effort switch
        {
            Low => "low",
            Max => "xhigh",
            _ => "medium"
        };

    private static bool IsDeepSeek(string? modelName) =>
        modelName is not null
        && modelName.Contains("deepseek", StringComparison.OrdinalIgnoreCase);

    private static bool IsQwen(string? modelName) =>
        modelName is not null
        && (modelName.Contains("qwen", StringComparison.OrdinalIgnoreCase)
            || modelName.Contains("qwq", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Models whose official APIs typically reject unknown thinking fields.
    /// </summary>
    private static bool IsFrontierCloudModel(string modelName)
    {
        var name = modelName.Trim();
        if (name.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("chatgpt-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("o1", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("o3", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("o4", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("claude", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("gemini", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("mistral", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("command-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("sonar", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}
