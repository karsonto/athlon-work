using System.Windows;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Optionally hides the Computer Use monitor around a desktop capture or input.
///
/// The monitor floats over everything, so a cursor-monitor BitBlt used to include the preview in
/// the screenshot the model reasoned from. Window-targeted Graphics Capture does not, so hiding
/// is off by default (<see cref="ComputerUseSettings.HideMonitorDuringCapture"/>) — the Hide/Show
/// cycle looked like the monitor was closing on every step.
/// </summary>
public sealed class ComputerUseCaptureGate(AppSettings settings)
{
    private readonly object _gate = new();
    private Window? _window;

    private bool HideDuringCapture => settings.ComputerUse.HideMonitorDuringCapture;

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
        if (!HideDuringCapture)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await action(cancellationToken).ConfigureAwait(false);
        }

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
