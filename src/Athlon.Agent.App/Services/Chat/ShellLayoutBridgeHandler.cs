using System.ComponentModel;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Rectangle (device-independent px, relative to the shell WebView) of a native WebView2 slot.</summary>
public readonly record struct NativeSlotRect(bool Visible, double X, double Y, double Width, double Height);

/// <summary>
/// Shell-level bridge for the single WebView: pushes the <c>layout</c> topic (mode, visibility,
/// widths, maximize state), persists sidebar/workspace widths from drags, and receives the
/// rectangle where native WebView2 hosts (browser, terminal) must be positioned.
/// </summary>
public sealed class ShellLayoutBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;

    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public ShellLayoutBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        RegisterMethods(_bridge);
        _shell.PropertyChanged += OnShellPropertyChanged;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    /// <summary>Last rectangle reported by the page for the native slot.</summary>
    public NativeSlotRect NativeSlot { get; private set; } = new(false, 0, 0, 0, 0);

    public event EventHandler<NativeSlotRect>? NativeSlotChanged;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("shell.setLayout", parameters =>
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

        bridge.RegisterSync("shell.reportNativeSlot", parameters =>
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

        bridge.RegisterSync("shell.getLayout", _ => BuildStateSnapshot());
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainShellViewModel.IsNavigationSidebarVisible):
            case nameof(MainShellViewModel.NavigationSidebarWidth):
            case nameof(MainShellViewModel.IsContextSidebarVisible):
            case nameof(MainShellViewModel.ContextSidebarWidth):
            case nameof(MainShellViewModel.IsWorkspaceMaximized):
            case nameof(MainShellViewModel.CurrentPage):
            case nameof(MainShellViewModel.CurrentPageView):
                SchedulePushState();
                break;
        }
    }

    public void SchedulePushState()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("layout", version, BuildStateSnapshot()));
        }));
    }

    public object BuildStateSnapshot() => new
    {
        mode = _shell.CurrentPage == AppPage.Chat ? "chat" : "sidebarOnly",
        sidebarVisible = _shell.IsNavigationSidebarVisible,
        sidebarWidth = _shell.NavigationSidebarWidth,
        workspaceVisible = _shell.IsContextSidebarVisible,
        workspaceWidth = _shell.ContextSidebarWidth,
        workspaceMaximized = _shell.IsWorkspaceMaximized,
    };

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.PropertyChanged -= OnShellPropertyChanged;
    }
}
