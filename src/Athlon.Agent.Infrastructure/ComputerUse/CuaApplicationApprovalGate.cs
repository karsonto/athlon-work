using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// Skips the approval card for a <c>cua</c> call whose application the user already allowed, which is
/// the behaviour dsh gets from saved application grants: the first use asks, later uses do not.
///
/// Only the application the arguments name is matched, and only against saved allowances. Panel-level
/// calls (<c>getCapabilities</c>, <c>listApps</c>) and unresolved handles stay unapproved, so the card
/// still appears whenever the target is not positively granted.
///
/// Explicit Approve/Deny from the card is recorded here so a refusal sticks and an allowance is not
/// inferred merely because approvals are disabled for the session.
/// </summary>
public sealed class CuaApplicationApprovalGate(ICuaApplicationGrantStore grants) : IToolApprovalGate
{
    public async ValueTask<bool> IsPreApprovedAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(definition.Name, "cua", StringComparison.Ordinal))
        {
            return false;
        }

        var target = ExtractTarget(arguments);
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var saved = await grants.ListAsync(cancellationToken).ConfigureAwait(false);
        return saved.Any(grant =>
            grant.Decision == CuaGrantDecision.Allowed
            && (Matches(grant.AppKey, target) || Matches(grant.DisplayName, target)));
    }

    public async ValueTask OnApprovalDecisionAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        ToolApprovalDecision decision,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(definition.Name, "cua", StringComparison.Ordinal))
        {
            return;
        }

        if (decision is not (ToolApprovalDecision.Approved or ToolApprovalDecision.Denied))
        {
            return;
        }

        var target = ExtractTarget(arguments);
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        // Prefer executablePath when the model/helper supplied it; otherwise the selector/process
        // name. Grants are per application identity, not per session.
        var appKey = ExtractAppKey(arguments) ?? target;
        var displayName = ExtractDisplayName(arguments) ?? target;
        var recorded = decision == ToolApprovalDecision.Approved
            ? CuaGrantDecision.Allowed
            : CuaGrantDecision.Denied;
        await grants.RecordAsync(appKey, displayName, recorded, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the application selector the call names. A handle id (<c>app-3</c>) is deliberately not
    /// matched: it cannot be tied back to a saved grant, so it keeps asking.
    /// </summary>
    private static string? ExtractTarget(ToolCallArguments arguments)
    {
        var raw = arguments.GetRawJson("params");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "executablePath", "processName", "app", "selector" })
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { } text
                    && !string.IsNullOrWhiteSpace(text)
                    && !LooksLikeHandleId(text))
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string? ExtractAppKey(ToolCallArguments arguments)
    {
        var raw = arguments.GetRawJson("params");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.TryGetProperty("executablePath", out var exe)
                && exe.ValueKind == JsonValueKind.String
                && exe.GetString() is { Length: > 0 } path)
            {
                return path;
            }

            if (root.TryGetProperty("processName", out var process)
                && process.ValueKind == JsonValueKind.String
                && process.GetString() is { Length: > 0 } name)
            {
                return name;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string? ExtractDisplayName(ToolCallArguments arguments)
    {
        var raw = arguments.GetRawJson("params");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            foreach (var name in new[] { "displayName", "title", "selector", "app" })
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } text
                    && !LooksLikeHandleId(text))
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static bool LooksLikeHandleId(string text) =>
        text.StartsWith("app-", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("win-", StringComparison.OrdinalIgnoreCase);

    private static bool Matches(string? saved, string target) =>
        !string.IsNullOrWhiteSpace(saved)
        && (saved.Contains(target, StringComparison.OrdinalIgnoreCase)
            || target.Contains(saved, StringComparison.OrdinalIgnoreCase));
}
