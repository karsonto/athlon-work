using Athlon.Agent.Core;

namespace Athlon.Agent.Core.Browser;

public sealed record BrowserPageInfo(string Url, string Title, string TabId = "");

/// <summary>One Browser workspace tab the model can address by <see cref="TabId"/>.</summary>
public sealed record BrowserTabSnapshot(string TabId, string Title, string Url, bool IsActive);

/// <summary>Capture of the active Browser tab, already stored as an attachment.</summary>
public sealed record BrowserScreenshotCapture(
    ImageAttachment Image,
    string Url,
    string Title,
    bool FullPage = false,
    bool Clipped = false);

public enum BrowserNavigateAction
{
    Url,
    Back,
    Forward,
    Reload,
}

/// <summary>UI-agnostic host for Browser Tab WebView automation.</summary>
public interface IBrowserAutomationHost
{
    /// <summary>
    /// Scopes later tab operations on this async flow to <paramref name="tabId"/>.
    /// Null or empty keeps the default active-tab resolution.
    /// </summary>
    IDisposable UseTab(string? tabId);

    Task<IReadOnlyList<BrowserTabSnapshot>> ListTabsAsync(CancellationToken cancellationToken = default);

    Task<BrowserTabSnapshot> CreateTabAsync(string? url = null, CancellationToken cancellationToken = default);

    Task<BrowserTabSnapshot> SelectTabAsync(string tabId, CancellationToken cancellationToken = default);

    Task EnsureBrowserTabAsync(CancellationToken cancellationToken = default);

    Task NavigateAsync(BrowserNavigateAction action, string? url = null, CancellationToken cancellationToken = default);

    Task<BrowserPageInfo> GetPageInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Captures the current Browser tab as PNG. <paramref name="fullPage"/> captures the document
    /// instead of the visible area. Returns null when no tab is open or the run has no session,
    /// without writing a file.
    /// </summary>
    Task<BrowserScreenshotCapture?> CaptureScreenshotAsync(
        bool fullPage = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs an ARIA host operation in the active Browser WebView.
    /// Returns a JSON object string (not double-encoded) with at least { "ok": bool, ... }.
    /// </summary>
    Task<string> ExecuteAriaAsync(string operation, string? argsJson = null, CancellationToken cancellationToken = default);

    Task<BrowserNetworkListResult> ListNetworkEntriesAsync(
        int limit,
        string? urlContains,
        CancellationToken cancellationToken = default);

    Task<BrowserNetworkEntryDetail> GetNetworkEntryAsync(
        string requestId,
        CancellationToken cancellationToken = default);

    Task<BrowserConsoleReadResult> ReadConsoleAsync(
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the cookies the browser stores for the given URL (or the active tab's
    /// URL when null). The URL may be an absolute http(s) URL or a bare host name.
    /// </summary>
    Task<IReadOnlyList<BrowserCookieEntry>> GetCookiesAsync(
        string? url,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BrowserRecordingSummary>> ListRecordingsAsync(
        CancellationToken cancellationToken = default);

    Task<BrowserRecordingReadResult> ReadRecordingAsync(
        string recordingId,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);

    Task<BrowserRecordingNetworkDetail> GetRecordingNetworkAsync(
        string recordingId,
        string requestId,
        CancellationToken cancellationToken = default);
}
