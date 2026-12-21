namespace Athlon.Agent.Core.ComputerUse;

public sealed class NullComputerUseAutomationHost : IComputerUseAutomationHost
{
    public static readonly NullComputerUseAutomationHost Instance = new();

    private NullComputerUseAutomationHost()
    {
    }

    public Task<ComputerUseObservation> ObserveAsync(
        ComputerUseObserveRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<ComputerUseObservation>(Unavailable());

    public Task<ComputerUseObservation> InteractAsync(
        ComputerUseInteractRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<ComputerUseObservation>(Unavailable());

    public Task<string> WaitAsync(
        ComputerUseWaitRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<string>(Unavailable());

    /// <summary>
    /// Succeeds: this host never injects input, so there is nothing held. Cleanup paths must not be
    /// the place that throws "unavailable".
    /// </summary>
    public Task ReleaseInputsAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public void Abort()
    {
        // Nothing to interrupt.
    }

    public void KeepAgentInForeground()
    {
        // No shell window in this host.
    }

    private static InvalidOperationException Unavailable() =>
        new("Computer Use automation is unavailable in this host.");
}
