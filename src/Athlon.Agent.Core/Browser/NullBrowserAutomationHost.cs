namespace Athlon.Agent.Core.Browser;

public sealed class NullBrowserWorkspaceState : IBrowserWorkspaceState
{
    public static NullBrowserWorkspaceState Instance { get; } = new();

    public bool HasOpenBrowserTab => false;
}

public sealed class NullBrowserAutomationHost : IBrowserAutomationHost
{
    public static NullBrowserAutomationHost Instance { get; } = new();

    public IDisposable UseTab(string? tabId) => NullTabScope.Instance;

    public Task<IReadOnlyList<BrowserTabSnapshot>> ListTabsAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<BrowserTabSnapshot>>(
            new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserTabSnapshot> CreateTabAsync(string? url = null, CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserTabSnapshot>(
            new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserTabSnapshot> SelectTabAsync(string tabId, CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserTabSnapshot>(
            new InvalidOperationException("Browser automation host is not available."));

    public Task EnsureBrowserTabAsync(CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("Browser automation host is not available."));

    private sealed class NullTabScope : IDisposable
    {
        public static NullTabScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }

    public Task NavigateAsync(BrowserNavigateAction action, string? url = null, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserPageInfo> GetPageInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserPageInfo>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserScreenshotCapture?> CaptureScreenshotAsync(
        bool fullPage = false,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserScreenshotCapture?>(new InvalidOperationException("Browser automation host is not available."));

    public Task<string> ExecuteAriaAsync(string operation, string? argsJson = null, CancellationToken cancellationToken = default) =>
        Task.FromException<string>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserNetworkListResult> ListNetworkEntriesAsync(
        int limit,
        string? urlContains,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserNetworkListResult>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserNetworkEntryDetail> GetNetworkEntryAsync(
        string requestId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserNetworkEntryDetail>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserConsoleReadResult> ReadConsoleAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserConsoleReadResult>(new InvalidOperationException("Browser automation host is not available."));

    public Task<IReadOnlyList<BrowserCookieEntry>> GetCookiesAsync(
        string? url,
        CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<BrowserCookieEntry>>(new InvalidOperationException("Browser automation host is not available."));

    public Task<IReadOnlyList<BrowserRecordingSummary>> ListRecordingsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<BrowserRecordingSummary>>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserRecordingReadResult> ReadRecordingAsync(
        string recordingId,
        int offset,
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserRecordingReadResult>(new InvalidOperationException("Browser automation host is not available."));

    public Task<BrowserRecordingNetworkDetail> GetRecordingNetworkAsync(
        string recordingId,
        string requestId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BrowserRecordingNetworkDetail>(new InvalidOperationException("Browser automation host is not available."));
}
