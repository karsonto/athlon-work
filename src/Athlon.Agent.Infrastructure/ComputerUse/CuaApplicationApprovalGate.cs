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

            foreach (var name in new[] { "app", "selector" })
            {
                if (root.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { } text
                    && !string.IsNullOrWhiteSpace(text))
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

    private static bool Matches(string? saved, string target) =>
        !string.IsNullOrWhiteSpace(saved)
        && (saved.Contains(target, StringComparison.OrdinalIgnoreCase)
            || target.Contains(saved, StringComparison.OrdinalIgnoreCase));
}
