using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Narrow surface for edit / regenerate. Implemented by the shell so the rewrite
/// service never depends on <c>MainShellViewModel</c> members.
/// </summary>
public interface IChatTurnRewriteHost
{
    bool IsBusy { get; }
    string DisplayedSessionId { get; }
    ChatPageViewModel ChatPage { get; }

    Task EnsureDisplayedSessionReadyAsync();
    Task<IReadOnlyList<ChatMessage>> LoadDisplayedHumanTrackAsync();
    string ResolveDisplayedMessageId(string messageId, IReadOnlyList<ChatMessage> humanTrack);
    Task TruncateFromUserTurnAsync(IReadOnlyList<string> userMessageIdsLastToFirst);
    void RestoreTurnToComposer(ChatMessage userMessage);
    Task SendComposerAsync();
    void NotifyRewriteBusy();
    void NotifyRewriteFailed();
    void FocusComposer();
}
