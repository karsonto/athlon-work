using System.Windows;
using System.Windows.Threading;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// WebView2 shell surface: init, bridge RPC, state patches. Workspace and main shell both expose this;
/// only the main shell also implements <see cref="IChatTimelineSurface"/>.
/// </summary>
public interface IReactShellHost
{
    WebBridgeDispatcher Bridge { get; }

    string ShellViewMode { get; set; }

    bool IsShellInitialized { get; }

    Dispatcher Dispatcher { get; }

    event EventHandler? ShellReady;

    event EventHandler? ShellPainted;

    event EventHandler<string>? InitializationFailed;

    event EventHandler<string>? ScriptExecutionFailed;

    void NudgeComposition();

    /// <summary>
    /// Moves Win32/WPF keyboard focus into the hosted WebView2. DOM focus alone is not enough
    /// when the request came from a native WPF control.
    /// </summary>
    void FocusShell();

    /// <summary>WPF hit-test helper for native context menus anchored to React coordinates.</summary>
    Point PointToScreen(Point point);

    /// <summary>Hosting visual for <see cref="System.Windows.Controls.Primitives.Popup"/> / context menus.</summary>
    UIElement PlacementTarget { get; }

    Task PostRawJsonAsync(string json);

    Task PostStatePatchAsync(string topic, long version, object state);

    Task PostHostEventAsync(string eventName, object? payload = null);

    Task ApplyI18nAsync();

    Task ApplyThemeStylesAsync();
}
