using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Truncates the displayed transcript from the owning user turn, then either
/// refills the composer (edit) or immediately resends (regenerate).
/// </summary>
public sealed class ChatTurnRewriteService
{
    private readonly IChatTurnRewriteHost _host;
    private int _inProgress;

    public ChatTurnRewriteService(IChatTurnRewriteHost host)
    {
        _host = host;
    }

    public Task EditAsync(string? messageId) => RewriteAsync(messageId, resend: false);

    public Task RegenerateAsync(string? messageId) => RewriteAsync(messageId, resend: true);

    private async Task RewriteAsync(string? messageId, bool resend)
    {
        if (string.IsNullOrWhiteSpace(messageId) || Interlocked.Exchange(ref _inProgress, 1) == 1)
        {
            return;
        }

        try
        {
            if (_host.IsBusy)
            {
                _host.NotifyRewriteBusy();
                return;
            }

            await _host.EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
            var human = await _host.LoadDisplayedHumanTrackAsync().ConfigureAwait(true);
            var resolvedId = _host.ResolveDisplayedMessageId(messageId, human);
            var owner = SessionTurnRewrite.FindOwningUserMessage(human, resolvedId);
            if (owner is null)
            {
                _host.NotifyRewriteFailed();
                return;
            }

            var laterUserIds = SessionTurnRewrite.UserIdsFrom(human, owner.Id);
            if (laterUserIds.Count == 0)
            {
                _host.NotifyRewriteFailed();
                return;
            }

            var captured = owner;
            var idsLastToFirst = laterUserIds.Reverse().ToArray();
            await _host.TruncateFromUserTurnAsync(idsLastToFirst).ConfigureAwait(true);
            _host.RestoreTurnToComposer(captured);

            if (resend)
            {
                await _host.SendComposerAsync().ConfigureAwait(true);
            }
            else
            {
                _host.FocusComposer();
            }
        }
        catch
        {
            _host.NotifyRewriteFailed();
        }
        finally
        {
            Interlocked.Exchange(ref _inProgress, 0);
        }
    }
}
