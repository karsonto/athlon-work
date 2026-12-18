using System.Windows;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// <see cref="ICuaActivityHighlighter"/> backed by <see cref="Windows.CuaActivityIndicatorWindow"/>.
///
/// Callers sit on a tool-invocation thread while the indicator is WPF, so every draw is marshalled to
/// the dispatcher and never awaited. A missing dispatcher (shutdown, headless test host) degrades to
/// a no-op instead of throwing into the Computer Use operation.
/// </summary>
public sealed class ComputerUseActivityHighlighter(AppSettings settings) : ICuaActivityHighlighter
{
    private readonly object _gate = new();
    private Windows.CuaActivityIndicatorWindow? _window;

    public bool IsEnabled => settings.ComputerUse.ShowActivityIndicator;

    public void HighlightPoint(int x, int y, string? label = null)
    {
        if (!IsEnabled)
        {
            return;
        }

        RunOnUiThread(window => window.PulsePoint(x, y));
    }

    public void HighlightRect(int x, int y, int width, int height, string? label = null)
    {
        if (!IsEnabled)
        {
            return;
        }

        RunOnUiThread(window => window.OutlineRect(x, y, width, height));
    }

    private void RunOnUiThread(Action<Windows.CuaActivityIndicatorWindow> draw)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            dispatcher.Invoke(() =>
            {
                var window = EnsureWindow();
                if (window is null)
                {
                    return;
                }

                draw(window);
            });
        }
        catch (InvalidOperationException)
        {
            // The dispatcher shut down between the null check and Invoke.
        }
        catch (TaskCanceledException)
        {
            // Application shutdown raced the draw.
        }
    }

    /// <summary>Creates and shows the overlay once, on the UI thread.</summary>
    private Windows.CuaActivityIndicatorWindow? EnsureWindow()
    {
        lock (_gate)
        {
            if (_window is { IsLoaded: true } existing)
            {
                return existing;
            }

            if (_window is not null)
            {
                // A window that never finished loading is replaced rather than reused.
                return null;
            }

            var window = new Windows.CuaActivityIndicatorWindow();
            window.Closed += (_, _) =>
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_window, window))
                    {
                        _window = null;
                    }
                }
            };

            _window = window;
            window.Show();
            return window;
        }
    }
}
