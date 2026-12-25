using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Diagnostics;

namespace Athlon.Agent.App.Controls;

public partial class WebChatView
{
    /// <summary>
    /// Swaps a previously rendered session back in before the host reloads disk state.
    /// A miss leaves the outgoing timeline on screen so the later replay can replace it.
    /// </summary>
    public async Task<bool> TryRestoreCachedSessionAsync(string sessionId)
    {
        if (!EnableTimeline || string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        await EnsureReadyAsync().ConfigureAwait(true);
        if (!_documentReady || ChatWebView?.CoreWebView2 is null || !CanRender())
        {
            return false;
        }

        var generation = StartRenderGeneration();
        _needsRender = false;
        return await TrySwitchSessionSnapshotAsync(sessionId, revision: null, generation)
            .ConfigureAwait(true);
    }
}
