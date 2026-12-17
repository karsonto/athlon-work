using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Streaming;

namespace Athlon.Agent.App.Services;

public sealed partial class SessionTurnUiController
{
    private async Task<ToolApprovalDecision> RequestToolApprovalAsync(
        PendingToolApproval approval,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var arguments = ToolMessageDisplayParser.FormatArgumentsFull(approval.Arguments, approval.ToolName);
        if (arguments.Length > 1200)
        {
            arguments = arguments[..1200] + "…";
        }

        var completion = new TaskCompletionSource<ToolApprovalDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingUiApproval(approval, arguments, completion);
        if (!_pendingApprovals.TryAdd(approval.ToolCallId, pending))
        {
            throw new InvalidOperationException(
                $"Tool approval '{approval.ToolCallId}' is already pending.");
        }

        try
        {
            await RunOnUiWithinAsync(() => EnsureToolApprovalBubble(pending)).ConfigureAwait(false);

            if (IsDisplayed)
            {
                await WithinAsync(ShowToolApprovalAsync(pending)).ConfigureAwait(false);
            }

            RaisePendingApprovalsChanged();

            var decision = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await RunOnUiWithinAsync(() => ApplyToolApprovalDecisionToViewModel(approval.ToolCallId, decision))
                .ConfigureAwait(false);

            if (IsDisplayed)
            {
                await WithinAsync(ResolveToolApprovalAsync(approval.ToolCallId, decision)).ConfigureAwait(false);
            }

            return decision;
        }
        finally
        {
            _pendingApprovals.TryRemove(approval.ToolCallId, out _);
            RaisePendingApprovalsChanged();
        }
    }

    internal int PendingApprovalCount => _pendingApprovals.Count;

    /// <summary>
    /// Raised when a tool approval appears or resolves while the Computer Use overlay is the only
    /// visible shell surface. The overlay has no <c>WebChatView</c>, so without this the approval
    /// card would render only in the minimized main window and the run would deadlock.
    /// </summary>
    internal event EventHandler? PendingApprovalsChanged;

    /// <summary>Pending approvals in arrival order, for display outside the chat surface.</summary>
    internal IReadOnlyList<PendingToolApproval> PendingApprovalsSnapshot =>
        _pendingApprovals.Values.Select(pending => pending.Approval).ToList();

    private void RaisePendingApprovalsChanged() => PendingApprovalsChanged?.Invoke(this, EventArgs.Empty);

    private void EnsureToolApprovalBubble(PendingUiApproval pending)
    {
        var existing = FindToolMessage(pending.Approval.ToolCallId);
        if (existing is not null)
        {
            existing.MarkAwaitingApproval(pending.Arguments);
            DispatchApprovalToolCardIfNeeded(existing, pending, createdNew: false);
            RequestScrollImmediate();
            return;
        }

        var toolCall = new AgentToolCall(
            pending.Approval.ToolCallId,
            pending.Approval.ToolName,
            pending.Approval.Arguments);
        var bubble = ChatMessageViewModel.CreatePendingTool(toolCall);
        bubble.MarkAwaitingApproval(pending.Arguments);
        Messages.Add(bubble);
        TrimMessagesIfNeeded();
        DispatchApprovalToolCardIfNeeded(bubble, pending, createdNew: true);
        RequestScrollImmediate();
    }

    private void ApplyToolApprovalDecisionToViewModel(string toolCallId, ToolApprovalDecision decision)
    {
        FindToolMessage(toolCallId)?.ApplyToolApprovalDecision(decision);
    }

    private void DispatchApprovalToolCardIfNeeded(
        ChatMessageViewModel bubble,
        PendingUiApproval pending,
        bool createdNew)
    {
        if (!createdNew || !IsDisplayed || ChatView is null)
        {
            return;
        }

        var toolCallId = bubble.ToolCallId ?? pending.Approval.ToolCallId;
        _ = ChatView.DispatchEventAsync(new AgentStreamEvent.ToolCallStart(toolCallId, pending.Approval.ToolName, null));
        if (!string.IsNullOrWhiteSpace(pending.Arguments))
        {
            _ = ChatView.DispatchEventAsync(new AgentStreamEvent.ToolCallArgs(toolCallId, pending.Arguments));
        }

        _ = ChatView.DispatchEventAsync(new AgentStreamEvent.ToolCallEnd(toolCallId));
    }

    internal bool TryResolveToolApproval(string toolCallId, ToolApprovalDecision decision) =>
        _pendingApprovals.TryGetValue(toolCallId, out var pending)
        && pending.Completion.TrySetResult(decision);

    private void OnToolApprovalDecisionReceived(object? sender, ToolApprovalDecisionEventArgs e) =>
        TryResolveToolApproval(e.ToolCallId, e.Decision);

    private void ShowPendingApprovals()
    {
        _ = RestorePendingToolApprovalsAsync();
    }

    public async Task RestorePendingToolApprovalsAsync()
    {
        foreach (var pending in _pendingApprovals.Values)
        {
            await ShowToolApprovalAsync(pending).ConfigureAwait(true);
        }
    }

    private Task ShowToolApprovalAsync(PendingUiApproval pending) =>
        RunOnUiTaskAsync(() => ChatView?.ShowToolApprovalAsync(pending.Approval, pending.Arguments)
            ?? Task.CompletedTask);

    private Task ResolveToolApprovalAsync(string toolCallId, ToolApprovalDecision decision) =>
        RunOnUiTaskAsync(() => ChatView?.ResolveToolApprovalAsync(toolCallId, decision)
            ?? Task.CompletedTask);

    /// <summary>
    /// UI hops inside an approval are bookkeeping. A dispatcher that is not pumping, or a chat
    /// callback that never returns, must not keep the decision task incomplete.
    /// </summary>
    private static readonly TimeSpan UiCallbackTimeout = TimeSpan.FromSeconds(2);

    private Task RunOnUiWithinAsync(Action action) => WithinAsync(RunOnUiAsync(action));

    private async Task WithinAsync(Task uiTask)
    {
        try
        {
            await uiTask.WaitAsync(UiCallbackTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The dispatcher never ran the callback. The approval decision still stands.
        }
    }

    private sealed record PendingUiApproval(
        PendingToolApproval Approval,
        string Arguments,
        TaskCompletionSource<ToolApprovalDecision> Completion);
}
