using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.ViewModels;

public partial class MainShellViewModel : IChatTurnRewriteHost
{
    string IChatTurnRewriteHost.DisplayedSessionId => _displayedSessionId;

    Task IChatTurnRewriteHost.EnsureDisplayedSessionReadyAsync() =>
        EnsureDisplayedSessionReadyAsync();

    Task<IReadOnlyList<ChatMessage>> IChatTurnRewriteHost.LoadDisplayedHumanTrackAsync() =>
        _sessionSurface.LoadHumanTrackAsync(_session);

    string IChatTurnRewriteHost.ResolveDisplayedMessageId(
        string messageId,
        IReadOnlyList<ChatMessage> humanTrack) =>
        ResolveDisplayedTimelineMessageId(messageId, humanTrack);

    async Task IChatTurnRewriteHost.TruncateFromUserTurnAsync(
        IReadOnlyList<string> userMessageIdsLastToFirst)
    {
        CancelPendingSessionLoad();
        _displayedSessionReady = null;

        foreach (var userMessageId in userMessageIdsLastToFirst)
        {
            _session = await _sessionSurface.CommitDeleteTurnAsync(_session, userMessageId)
                .ConfigureAwait(true);
        }

        _olderDisplayCursor = null;
        _runtime.DiscardPending(_displayedSessionId);
        var display = await _sessionSurface.LoadHumanTrackAsync(_session).ConfigureAwait(true);
        await _runtime.ReplaceDisplayAsync(_session, display).ConfigureAwait(true);
        _runtime.Attach(_session, hydrated: true);
        _sessionNavigation.Invalidate(_session.Id);
        _activeUi.ReplayCache?.Remove(_session.Id);
        _activeUi.ChatView?.InvalidateSessionSnapshotInPage(_session.Id);
        _activeUi.UpdateSurfaceCursor(null);

        await _activeUi.HydrateDisplayAsync(
            _session,
            display,
            synthesizeInterruptedToolResults: false).ConfigureAwait(true);
        if (_savedChatView is not null)
        {
            await _savedChatView.SetOlderMessagesAvailableAsync(false).ConfigureAwait(true);
        }

        NotifyCommandStatesChanged();
        await RefreshSessionHistoryAsync().ConfigureAwait(true);
        _compactionService.ClearPromptPressure(_session.Id);
        RefreshContextOccupancy();
    }

    void IChatTurnRewriteHost.RestoreTurnToComposer(ChatMessage userMessage) =>
        ChatPage.RestoreTurnToComposer(userMessage);

    async Task IChatTurnRewriteHost.SendComposerAsync()
    {
        if (ChatPage.SendCommand.CanExecute(null))
        {
            await ChatPage.SendCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    void IChatTurnRewriteHost.NotifyRewriteBusy() =>
        ShowShellToast(_loc["Chat_RewriteBusy"], ShellToastKind.Info);

    void IChatTurnRewriteHost.NotifyRewriteFailed() =>
        ShowShellToast(_loc["Chat_RewriteFailed"], ShellToastKind.Error);

    void IChatTurnRewriteHost.FocusComposer() => ChatPage.RequestFocusComposer();
}
