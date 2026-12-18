using System.Windows;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Hides the Computer Use monitor around a desktop capture.
///
/// The monitor floats over everything, so without this it lands in the very screenshot the model
/// reasons from — the model then "sees" its own preview and clicks into it. The gate hides it, waits
/// one frame, lets the capture run, and puts it back.
/// </summary>
public sealed class ComputerUseCaptureGate(AppSettings settings)
{
    private readonly object _gate = new();
    private Window? _window;

    private int HideDelayMs => Math.Max(0, settings.ComputerUse.OverlayHideDelayMs);

    public void Register(Window window)
    {
        lock (_gate)
        {
            _window = window;
        }
    }

    public void Unregister(Window window)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        }
    }

    public async Task<T> RunHiddenFromCaptureAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        var window = Current();
        var restore = window is { IsVisible: true };
        if (restore)
        {
            try
            {
                if (window!.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
                {
                    restore = false;
                }
                else
                {
                    await window.Dispatcher.InvokeAsync(window.Hide);
                }
            }
            catch (InvalidOperationException)
            {
                restore = false;
            }
            catch (TaskCanceledException)
            {
                restore = false;
            }
        }

        try
        {
            if (restore && HideDelayMs > 0)
            {
                await Task.Delay(HideDelayMs, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (restore && window is not null)
            {
                try
                {
                    if (ReferenceEquals(Current(), window)
                        && !window.Dispatcher.HasShutdownStarted
                        && !window.Dispatcher.HasShutdownFinished)
                    {
                        await window.Dispatcher.InvokeAsync(() =>
                        {
                            if (!window.IsVisible)
                            {
                                window.Show();
                            }
                        });
                    }
                }
                catch (InvalidOperationException)
                {
                    // The user closed the monitor while the action was running.
                }
                catch (TaskCanceledException)
                {
                    // The dispatcher shut down while the action was running.
                }
            }
        }
    }

    private Window? Current()
    {
        lock (_gate)
        {
            return _window;
        }
    }
}
