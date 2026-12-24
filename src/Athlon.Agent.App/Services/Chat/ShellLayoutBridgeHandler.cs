using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.Services;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Rectangle (device-independent px, relative to the shell WebView) of a native WebView2 slot.</summary>
public readonly record struct NativeSlotRect(bool Visible, double X, double Y, double Width, double Height);

/// <summary>
/// Shell-level bridge for the single WebView: <c>shell.*</c> RPC (layout, theme, sidebars,
/// error banner, navigateChat, capture/record), pushes the <c>layout</c> topic, and receives
/// native WebView2 slot rectangles for browser/terminal hosts.
/// </summary>
public sealed class ShellLayoutBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly IShellLayoutBridgeHost _shell;
    private readonly Dispatcher _dispatcher;
    private readonly BridgeStatePusher _pusher;
    private readonly Action? _notifyComposerPush;
    private readonly Action? _dismissNativeMenus;

    private bool _disposed;

    public ShellLayoutBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        IShellLayoutBridgeHost shell,
        Dispatcher dispatcher,
        Action? notifyComposerPush = null,
        Action? dismissNativeMenus = null)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;
        _notifyComposerPush = notifyComposerPush;
        _dismissNativeMenus = dismissNativeMenus;

        _pusher = new BridgeStatePusher(
            "layout",
            _postJson,
            _isReady,
            BuildStateSnapshot,
            _dispatcher);

        RegisterMethods(_bridge);
        _shell.PropertyChanged += OnShellPropertyChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    /// <summary>Optional WPF floating record toolbar host (set by MainWindow after construction).</summary>
    public RecordWindowHost? RecordWindow { get; set; }

    /// <summary>Last rectangle reported by the page for the native slot.</summary>
    public NativeSlotRect NativeSlot { get; private set; } = new(false, 0, 0, 0, 0);

    public event EventHandler<NativeSlotRect>? NativeSlotChanged;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync(WebBridgeMethods.Shell.SetLayout, parameters =>
        {
            // Dragging updates the in-memory width live; commit persists it to settings once.
            if (TryGetDouble(parameters, "sidebarWidth", out var sidebarWidth))
            {
                _shell.UpdateNavigationSidebarWidth(sidebarWidth);
            }

            if (TryGetDouble(parameters, "workspaceWidth", out var workspaceWidth))
            {
                _shell.UpdateContextSidebarWidth(workspaceWidth);
            }

            if (TryGetBool(parameters, "commit", out var commit) && commit)
            {
                _ = _shell.PersistUiLayoutForSidebarAsync();
            }

            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ReportNativeSlot, parameters =>
        {
            var visible = TryGetBool(parameters, "visible", out var v) && v;
            TryGetDouble(parameters, "x", out var x);
            TryGetDouble(parameters, "y", out var y);
            TryGetDouble(parameters, "width", out var width);
            TryGetDouble(parameters, "height", out var height);

            var rect = new NativeSlotRect(visible && width > 0 && height > 0, x, y, width, height);
            if (rect != NativeSlot)
            {
                NativeSlot = rect;
                NativeSlotChanged?.Invoke(this, rect);
            }

            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.GetLayout, _ => BuildStateSnapshot());

        bridge.RegisterSync(WebBridgeMethods.Shell.DismissNativeMenus, _ =>
        {
            _dismissNativeMenus?.Invoke();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.NavigateChat, _ =>
        {
            _shell.CurrentPage = AppPage.Chat;
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ToggleTheme, _ =>
        {
            if (_shell.ToggleThemeCommand.CanExecute(null))
            {
                _shell.ToggleThemeCommand.Execute(null);
            }

            SchedulePushState();
            NotifyComposerPush();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ToggleContextSidebar, _ =>
        {
            if (_shell.ToggleContextSidebarCommand.CanExecute(null))
            {
                _shell.ToggleContextSidebarCommand.Execute(null);
            }

            SchedulePushState();
            NotifyComposerPush();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ToggleNavigationSidebar, _ =>
        {
            if (_shell.ToggleNavigationSidebarCommand.CanExecute(null))
            {
                _shell.ToggleNavigationSidebarCommand.Execute(null);
            }

            SchedulePushState();
            NotifyComposerPush();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ErrorDismiss, _ =>
        {
            _shell.ErrorBanner.Dismiss();
            NotifyComposerPush();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Shell.ErrorResume, async _ =>
        {
            if (_shell.ErrorBanner.ResumeCommand.CanExecute(null))
            {
                await _shell.ErrorBanner.ResumeCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            NotifyComposerPush();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.CaptureWindow, _ =>
        {
            WindowCaptureService.ScreenRect? exclude = null;
            if (RecordWindow is not null
                && RecordWindow.TryGetExcludeScreenRect(out var l, out var t, out var w, out var h))
            {
                exclude = new WindowCaptureService.ScreenRect(l, t, w, h);
            }

            var capture = WindowCaptureService.CaptureMainWindow(exclude);
            return new
            {
                pngBase64 = capture.PngBase64,
                width = capture.Width,
                height = capture.Height,
                contentLeft = capture.ContentLeft,
                contentTop = capture.ContentTop,
                contentWidth = capture.ContentWidth,
                contentHeight = capture.ContentHeight,
                mimeType = "image/png"
            };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.OpenRecordWindow, _ =>
        {
            _dispatcher.Invoke(() => RecordWindow?.Open());
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.ReportRecordState, parameters =>
        {
            var phase = GetString(parameters, "phase") ?? "idle";
            var error = GetString(parameters, "error");
            long elapsedMs = 0;
            if (parameters.HasValue
                && parameters.Value.ValueKind == JsonValueKind.Object
                && parameters.Value.TryGetProperty("elapsedMs", out var elapsedEl)
                && elapsedEl.TryGetInt64(out var elapsed))
            {
                elapsedMs = elapsed;
            }

            var hasRecording = false;
            if (parameters.HasValue
                && parameters.Value.ValueKind == JsonValueKind.Object
                && parameters.Value.TryGetProperty("hasRecording", out var hasEl)
                && (hasEl.ValueKind == JsonValueKind.True || hasEl.ValueKind == JsonValueKind.False))
            {
                hasRecording = hasEl.GetBoolean();
            }

            _dispatcher.Invoke(() => RecordWindow?.ApplyState(phase, elapsedMs, error, hasRecording));
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.SaveCapturePng, parameters =>
        {
            var base64 = GetString(parameters, "pngBase64");
            if (string.IsNullOrWhiteSpace(base64))
            {
                return new { ok = false, error = "missing pngBase64" };
            }

            var bytes = Convert.FromBase64String(base64);
            var suggested = GetString(parameters, "fileName");
            var saved = WindowCaptureService.TrySavePngWithDialog(bytes, suggested, out var path);
            return new { ok = saved, path };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.CopyCapturePng, parameters =>
        {
            var base64 = GetString(parameters, "pngBase64");
            if (string.IsNullOrWhiteSpace(base64))
            {
                return new { ok = false, error = "missing pngBase64" };
            }

            WindowCaptureService.CopyPngToClipboard(Convert.FromBase64String(base64));
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Shell.SaveCaptureVideo, parameters =>
        {
            var base64 = GetString(parameters, "videoBase64");
            if (string.IsNullOrWhiteSpace(base64))
            {
                return new { ok = false, error = "missing videoBase64" };
            }

            var bytes = Convert.FromBase64String(base64);
            var suggested = GetString(parameters, "fileName");
            var mimeType = GetString(parameters, "mimeType");
            var saved = WindowCaptureService.TrySaveVideoWithDialog(bytes, suggested, mimeType, out var path);
            return new { ok = saved, path };
        });
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IShellLayoutBridgeHost.IsNavigationSidebarVisible):
            case nameof(IShellLayoutBridgeHost.NavigationSidebarWidth):
            case nameof(IShellLayoutBridgeHost.IsContextSidebarVisible):
            case nameof(IShellLayoutBridgeHost.ContextSidebarWidth):
            case nameof(IShellLayoutBridgeHost.IsWorkspaceMaximized):
            case nameof(IShellLayoutBridgeHost.CurrentPage):
                SchedulePushState();
                break;
        }
    }

    public void SchedulePushState() => _pusher.Schedule();

    private void NotifyComposerPush() => _notifyComposerPush?.Invoke();

    private void OnThemeChanged(object? sender, EventArgs e) => SchedulePushState();

    public object BuildStateSnapshot()
    {
        var page = _shell.CurrentPage;
        var reactHosted = ReactHostedPages.Contains(page);
        return new
        {
            mode = reactHosted ? "chat" : "sidebarOnly",
            page = page.ToPageKey(),
            sidebarVisible = _shell.IsNavigationSidebarVisible,
            sidebarWidth = _shell.NavigationSidebarWidth,
            // Workspace pane only applies on Chat; other React pages hide it.
            workspaceVisible = page == AppPage.Chat && _shell.IsContextSidebarVisible,
            workspaceWidth = _shell.ContextSidebarWidth,
            workspaceMaximized = page == AppPage.Chat && _shell.IsWorkspaceMaximized,
            isDarkTheme = AppThemeManager.CurrentKind == AppThemeKind.Dark,
            themeToggleTooltip = _shell.ThemeToggleToolTip ?? string.Empty,
            contextSidebarToggleTooltip = _shell.ContextSidebarToggleToolTip ?? string.Empty,
            navigationSidebarToggleTooltip = _shell.NavigationSidebarToggleToolTip ?? string.Empty,
        };
    }

    private static bool TryGetDouble(JsonElement? parameters, string name, out double value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetDouble(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetBool(JsonElement? parameters, string name, out bool value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && (el.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    private static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        _shell.PropertyChanged -= OnShellPropertyChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
        RecordWindow?.Dispose();
        RecordWindow = null;
    }
}
