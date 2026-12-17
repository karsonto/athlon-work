using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Timeline page → host payloads (Envelope B). Kept out of Controls so turn UI can depend on chat contracts only.</summary>
public sealed record ToolApprovalDecisionEventArgs(
    string ToolCallId,
    ToolApprovalDecision Decision);

public sealed record SubAgentStopRequestedEventArgs(string ToolCallId);

public sealed record ToolDetailRequestEventArgs(
    string? MessageId,
    string? ToolCallId,
    string? RequestId);

public sealed record ReviewFilesRequestedEventArgs(string EntryId, string? Path);

public sealed record ReportDownloadRequest(string MessageId, string Format);

/// <summary>Payload for legacy timeline <c>planClarifySubmit</c> messages.</summary>
public sealed class PlanClarifySubmitEventArgs : EventArgs
{
    public PlanClarifySubmitEventArgs(
        string? requestId,
        IReadOnlyDictionary<string, string[]>? answers,
        string? notes)
    {
        RequestId = requestId;
        Answers = answers;
        Notes = notes;
    }

    public string? RequestId { get; }

    public IReadOnlyDictionary<string, string[]>? Answers { get; }

    public string? Notes { get; }
}
