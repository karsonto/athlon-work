using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Browser;

/// <summary>
/// Loads documents into a Browser WebView.
/// Profile and HTTP caches can keep serving the previous document after a refresh, and
/// navigating to the URL already in <c>Source</c> may not create a new document.
/// Reloads and same-URL opens therefore hard-reload with the cache bypassed, and every
/// load waits until the new document commits.
/// </summary>
internal static class BrowserDocumentLoad
{
    internal const int NavigationTimeoutSeconds = 15;

    internal enum FileLoad
    {
        DefaultNavigate,
        HttpReloadIgnoringCache,
        FileNavigateBypassingCache,
        FileReloadIgnoringCache,
    }

    private static readonly ConditionalWeakTable<CoreWebView2, StrongBox<int>> HardReloadDepth = new();

    internal static bool IsFileUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile;

    internal static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    internal static bool IsSameFile(string? currentUrl, string targetUrl)
    {
        if (!IsFileUrl(currentUrl) || !IsFileUrl(targetUrl))
        {
            return false;
        }

        var current = new Uri(currentUrl!);
        var target = new Uri(targetUrl);
        return string.Equals(NormalizePath(current), NormalizePath(target), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSameHttpDocument(string? currentUrl, string targetUrl)
    {
        if (!IsHttpUrl(currentUrl) || !IsHttpUrl(targetUrl))
        {
            return false;
        }

        return string.Equals(
            NormalizeHttpDocument(new Uri(currentUrl!)),
            NormalizeHttpDocument(new Uri(targetUrl)),
            StringComparison.OrdinalIgnoreCase);
    }

    internal static FileLoad Choose(string? currentUrl, string targetUrl)
    {
        if (IsFileUrl(targetUrl))
        {
            return IsSameFile(currentUrl, targetUrl)
                ? FileLoad.FileReloadIgnoringCache
                : FileLoad.FileNavigateBypassingCache;
        }

        return IsSameHttpDocument(currentUrl, targetUrl)
            ? FileLoad.HttpReloadIgnoringCache
            : FileLoad.DefaultNavigate;
    }

    internal static bool IsHardReload(CoreWebView2 webView) =>
        HardReloadDepth.TryGetValue(webView, out var depth) && depth.Value > 0;

    internal static async Task NavigateAsync(
        CoreWebView2 webView,
        string url,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (Choose(webView.Source, url))
        {
            case FileLoad.FileReloadIgnoringCache:
            case FileLoad.HttpReloadIgnoringCache:
                await ReloadAsync(webView, cancellationToken).ConfigureAwait(true);
                return;
            case FileLoad.FileNavigateBypassingCache:
                await LoadFileBypassingCacheAsync(
                        webView,
                        (view, token) => NavigateAndWaitAsync(view, url, token),
                        cancellationToken)
                    .ConfigureAwait(true);
                return;
            default:
                await NavigateAndWaitAsync(webView, url, cancellationToken).ConfigureAwait(true);
                return;
        }
    }

    internal static Task ReloadAsync(CoreWebView2 webView, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsFileUrl(webView.Source))
        {
            return ReloadIgnoringCacheAsync(webView, cancellationToken);
        }

        return LoadFileBypassingCacheAsync(webView, ReloadIgnoringCacheAsync, cancellationToken);
    }

    private static async Task LoadFileBypassingCacheAsync(
        CoreWebView2 webView,
        Func<CoreWebView2, CancellationToken, Task> load,
        CancellationToken cancellationToken)
    {
        await SetCacheDisabledAsync(webView, disabled: true).ConfigureAwait(true);
        try
        {
            await load(webView, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            await SetCacheDisabledAsync(webView, disabled: false).ConfigureAwait(true);
        }
    }

    private static Task NavigateAndWaitAsync(
        CoreWebView2 webView,
        string url,
        CancellationToken cancellationToken) =>
        RunAfterNavigationAsync(webView, () =>
        {
            webView.Navigate(url);
            return Task.CompletedTask;
        }, cancellationToken);

    private static async Task ReloadIgnoringCacheAsync(CoreWebView2 webView, CancellationToken cancellationToken)
    {
        var depth = HardReloadDepth.GetValue(webView, static _ => new StrongBox<int>());
        depth.Value++;
        try
        {
            await RunAfterNavigationAsync(webView, async () =>
            {
                try
                {
                    var payload = JsonSerializer.Serialize(new Dictionary<string, bool>
                    {
                        ["ignoreCache"] = true,
                    });
                    await webView.CallDevToolsProtocolMethodAsync("Page.reload", payload).ConfigureAwait(true);
                }
                catch
                {
                    webView.Reload();
                }
            }, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            depth.Value = Math.Max(0, depth.Value - 1);
        }
    }

    private static async Task SetCacheDisabledAsync(CoreWebView2 webView, bool disabled)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, bool>
            {
                ["cacheDisabled"] = disabled,
            });
            await webView.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", payload)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace(
                disabled
                    ? $"Browser cache bypass failed: {ex.Message}"
                    : $"Browser cache re-enable failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Subscribes to <see cref="CoreWebView2.NavigationCompleted"/> before <paramref name="start"/>
    /// so a document that commits during the start call is not missed.
    /// Cancelled navigations are ignored: a native refresh is replaced by a cache-bypassing reload.
    /// </summary>
    private static async Task RunAfterNavigationAsync(
        CoreWebView2 webView,
        Func<Task> start,
        CancellationToken cancellationToken)
    {
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
            {
                return;
            }

            webView.NavigationCompleted -= OnCompleted;
            if (e.IsSuccess)
            {
                completed.TrySetResult(true);
                return;
            }

            completed.TrySetException(
                new InvalidOperationException($"Navigation failed ({e.WebErrorStatus})."));
        }

        webView.NavigationCompleted += OnCompleted;
        try
        {
            await start().ConfigureAwait(true);
            await completed.Task
                .WaitAsync(TimeSpan.FromSeconds(NavigationTimeoutSeconds), cancellationToken)
                .ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Timed out waiting for the Browser page to finish loading.");
        }
        finally
        {
            webView.NavigationCompleted -= OnCompleted;
        }
    }

    private static string NormalizePath(Uri uri)
    {
        var path = uri.LocalPath;
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string NormalizeHttpDocument(Uri uri)
    {
        var builder = new UriBuilder(uri)
        {
            Fragment = string.Empty,
        };
        if ((builder.Scheme == Uri.UriSchemeHttp && builder.Port == 80)
            || (builder.Scheme == Uri.UriSchemeHttps && builder.Port == 443))
        {
            builder.Port = -1;
        }

        return builder.Uri.AbsoluteUri.TrimEnd('/');
    }
}
