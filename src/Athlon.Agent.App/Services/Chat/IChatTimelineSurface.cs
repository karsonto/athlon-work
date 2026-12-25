using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.SubAgents;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Chat timeline transport (replay / append / approvals / plan cards). Implemented by the main-shell
/// WebView; workspace hosts must not implement this so they do not carry the replay state machine.
/// </summary>
public interface IChatTimelineSurface
{
    event EventHandler<ToolApprovalDecisionEventArgs>? ToolApprovalDecisionReceived;

    event EventHandler<SubAgentStopRequestedEventArgs>? SubAgentStopRequested;

    event EventHandler? PlanBuildRequested;

    event EventHandler? PlanReviseRequested;

    event EventHandler<ReviewFilesRequestedEventArgs>? ReviewFilesRequested;

    event EventHandler<ToolDetailRequestEventArgs>? ToolDetailRequested;

    event EventHandler? OlderMessagesRequested;

    event EventHandler<string>? ForkChatRequested;

    event EventHandler<string>? DeleteChatRequested;

    event EventHandler<string>? ExpandCompactionRequested;

    event EventHandler<ReportDownloadRequest>? ReportDownloadRequested;

    event EventHandler<string>? ExternalLinkRequested;

    event EventHandler<string>? TeamTraceLinkRequested;

    event EventHandler<PlanClarifySubmitEventArgs>? PlanClarifySubmitRequested;

    ChatTtsController? TtsController { get; set; }

    Task LoadMessagesAsync(
        IReadOnlyList<ChatMessageViewModel> messages,
        bool showToolCalls = false,
        IReadOnlyList<ChatMessage>? activitySourceMessages = null,
        Athlon.Agent.Core.Plan.PlanRun? planRun = null,
        string? sessionId = null,
        ChatReplaySnapshotCache? replayCache = null);

    Task PrependMessagesAsync(
        IReadOnlyList<ChatMessageViewModel> messages,
        bool showToolCalls,
        bool hasOlderMessages);

    Task SetOlderMessagesAvailableAsync(bool hasOlderMessages);

    void InvalidateSessionSnapshotInPage(string? sessionId);

    /// <summary>
    /// Paint-first restore of a previously rendered session. Omits the content revision so the
    /// page can swap the cached timeline in before the host reloads disk state.
    /// </summary>
    Task<bool> TryRestoreCachedSessionAsync(string sessionId);

    Task ApplyAssistantMarkdownAsync(
        ChatMessageViewModel message,
        bool streaming = false,
        int? responseDurationMs = null,
        IReadOnlyList<ImageAttachment>? browserScreenshots = null,
        long? seq = null);

    Task ApplyAssistantStreamTextAsync(string messageId, string text, long? seq = null);

    Task ApplyToolResultMarkdownAsync(ChatMessageViewModel message);

    Task DispatchUserMessageAsync(ChatMessageViewModel message, long? seq = null);

    Task DispatchFilesChangedAsync(
        IReadOnlyList<ModifiedFileViewModel> files,
        bool upsert = true,
        string? turnAnchorId = null,
        long? seq = null);

    Task DispatchTurnActivityAsync(
        TurnActivitySummary summary,
        bool upsert = true,
        string? turnAnchorId = null,
        int activityBlockIndex = 0,
        long? seq = null);

    Task DispatchSubAgentCard(SubAgentCardUpdate update);

    Task DispatchTurnActivityOutputAsync(string toolCallId, string delta);

    Task DispatchEventAsync(AgentStreamEvent streamEvent);

    Task ShowToolApprovalAsync(PendingToolApproval approval, string arguments);

    Task ResolveToolApprovalAsync(string toolCallId, ToolApprovalDecision decision);

    Task ShowPlanReadyAsync(Athlon.Agent.Core.Plan.PlanRun run, long? seq = null);

    Task ClearPlanReadyAsync(string runId);

    Task PostToolDetailAsync(
        string? requestId,
        string? messageId,
        string? toolCallId,
        string? content);

    Task PushTtsConfigAsync();

    Task ScrollToBottomAsync();

    Task ScrollToBottomImmediateAsync();
}
