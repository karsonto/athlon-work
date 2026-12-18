namespace Athlon.Agent.Core.ComputerUse;

/// <summary>One operation the helper is about to run, as reported over the helper channel.</summary>
/// <param name="OperationId">Correlation id shared by the submit and prepare events.</param>
/// <param name="Method">Helper method the operation came from.</param>
/// <param name="InputKind">Pointer, key or text — the host only gates pointer input.</param>
/// <param name="PayloadJson">Raw event payload for hosts that render it (animations, notices).</param>
public sealed record CuaHelperOperation(
    string OperationId,
    string Method,
    string InputKind,
    string PayloadJson);

/// <summary>
/// Host-side observer for the helper's operation events, mirroring dsh's <c>cua/operation-submit</c>
/// and <c>cua/operation-prepare</c>.
///
/// Submit is informational. Prepare is the gate: the helper blocks pointer input until the host
/// acknowledges, so a host can draw where the click will land or refuse it outright. Text and key
/// input never waits.
/// </summary>
public interface ICuaHelperObserver
{
    /// <summary>Called once per operation before the helper validates it.</summary>
    void OnSubmitted(CuaHelperOperation operation);

    /// <summary>
    /// Called when a pointer operation is about to land. Returning false refuses it: the helper does
    /// not act and reports the unacknowledged result to the caller.
    /// </summary>
    ValueTask<bool> OnPreparingAsync(CuaHelperOperation operation, CancellationToken cancellationToken = default);
}

/// <summary>Observer that approves every operation and renders nothing.</summary>
public sealed class NullCuaHelperObserver : ICuaHelperObserver
{
    public static NullCuaHelperObserver Instance { get; } = new();

    public void OnSubmitted(CuaHelperOperation operation)
    {
    }

    public ValueTask<bool> OnPreparingAsync(CuaHelperOperation operation, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(true);
}
