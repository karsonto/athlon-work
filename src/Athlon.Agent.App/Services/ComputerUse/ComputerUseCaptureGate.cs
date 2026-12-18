namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Brackets a desktop capture so the app's own surfaces are not part of the screenshot.
///
/// Computer use used to run through a 420px preview window, and this hid that window around every
/// capture. The preview is gone — the chat page is the only computer-use surface now — so nothing
/// of ours floats over the target and the bracket runs the action unchanged. It stays a seam
/// because the three call sites still mark the capture window with it, and a future floating
/// surface would plug in here instead of being threaded through the host again.
/// </summary>
public sealed class ComputerUseCaptureGate
{
    public Task<T> RunHiddenFromCaptureAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return action(cancellationToken);
    }
}
