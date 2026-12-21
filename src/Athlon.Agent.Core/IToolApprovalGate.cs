namespace Athlon.Agent.Core;

/// <summary>
/// Lets a tool skip the approval card when the user already granted this exact target.
///
/// The approval pipeline asks per call. A tool whose target was already granted (for example a
/// desktop application the user allowed once) would otherwise interrupt the same workflow on every
/// action, which is what dsh avoids by saving the decision per application.
/// </summary>
public interface IToolApprovalGate
{
    /// <summary>
    /// Returns true when this call needs no new approval because the target is already granted.
    /// Implementations must be conservative: anything they cannot positively match stays unapproved.
    /// </summary>
    ValueTask<bool> IsPreApprovedAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Called after the user (or an automatic policy) decides on an approval card. Used to persist
    /// application grants for Computer Use so Approve/Deny stick across calls.
    /// </summary>
    ValueTask OnApprovalDecisionAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        ToolApprovalDecision decision,
        CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}

/// <summary>Gate used when no tool grants a narrow approval exemption.</summary>
public sealed class NullToolApprovalGate : IToolApprovalGate
{
    public static NullToolApprovalGate Instance { get; } = new();

    public ValueTask<bool> IsPreApprovedAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}
