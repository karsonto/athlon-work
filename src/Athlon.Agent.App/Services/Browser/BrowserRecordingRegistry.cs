using System.Collections.Concurrent;
using Athlon.Agent.Infrastructure.Browser;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Browser;

/// <summary>Per-tab live browser recordings.</summary>
public sealed class BrowserRecordingRegistry(BrowserRecordingFileStore store)
{
    private readonly ConcurrentDictionary<Guid, BrowserRecordingSession> _sessions = new();

    public bool IsRecording(Guid tabId) => _sessions.ContainsKey(tabId);

    public async Task StartAsync(Guid tabId, string sessionId, CoreWebView2 webView)
    {
        await StopAsync(tabId).ConfigureAwait(true);
        var recordingId = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var session = new BrowserRecordingSession(webView, store, sessionId, recordingId);
        await session.StartAsync().ConfigureAwait(true);
        _sessions[tabId] = session;
    }

    public async Task StopAsync(Guid tabId)
    {
        if (_sessions.TryRemove(tabId, out var session))
        {
            await session.StopAsync().ConfigureAwait(true);
        }
    }
}
