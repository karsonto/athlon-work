using System.Windows;
using Athlon.Agent.App.Windows;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Owns the WPF floating Record Window toolbar so it can sit above the chat WebView
/// and the native right workspace tools pane.
/// </summary>
public sealed class RecordWindowHost : IDisposable
{
    private readonly Window _owner;
    private readonly Func<string, object?, Task> _postHostEvent;
    private RecordWindowToolbarWindow? _window;
    private bool _disposed;

    public RecordWindowHost(Window owner, Func<string, object?, Task> postHostEvent)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _postHostEvent = postHostEvent ?? throw new ArgumentNullException(nameof(postHostEvent));
    }

    public void Open()
    {
        if (_disposed)
        {
            return;
        }

        if (_window is { IsLoaded: true })
        {
            _window.Activate();
            return;
        }

        var window = new RecordWindowToolbarWindow(_owner);
        window.CommandRequested += OnCommandRequested;
        window.Closed += OnWindowClosed;
        _window = window;
        window.Show();
        window.ApplyState("idle", 0, null, hasRecording: false);
    }

    public void ApplyState(string? phase, long elapsedMs, string? error, bool hasRecording)
    {
        _window?.ApplyState(phase ?? "idle", elapsedMs, error, hasRecording);
    }

    public void CloseUi(bool notifyEngine)
    {
        var window = _window;
        if (window is null)
        {
            if (notifyEngine)
            {
                _ = _postHostEvent("record.command", new { action = "close" });
            }

            return;
        }

        window.CommandRequested -= OnCommandRequested;
        window.Closed -= OnWindowClosed;
        _window = null;
        try
        {
            window.Close();
        }
        catch
        {
            /* ignore */
        }

        if (notifyEngine)
        {
            _ = _postHostEvent("record.command", new { action = "close" });
        }
    }

    public bool TryGetExcludeScreenRect(out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        return _window is not null && _window.TryGetScreenBounds(out left, out top, out width, out height);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseUi(notifyEngine: false);
    }

    private void OnCommandRequested(object? sender, string action)
    {
        if (string.Equals(action, "close", StringComparison.OrdinalIgnoreCase))
        {
            CloseUi(notifyEngine: true);
            return;
        }

        var privacy = _window?.PrivacyEnabled ?? true;
        _ = _postHostEvent("record.command", new { action, privacy });
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_window is null)
        {
            return;
        }

        _window.CommandRequested -= OnCommandRequested;
        _window.Closed -= OnWindowClosed;
        _window = null;
        _ = _postHostEvent("record.command", new { action = "close" });
    }
}
