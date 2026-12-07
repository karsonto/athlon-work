using System.Collections.Concurrent;

namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Provider-reported prompt size plus the id of the last session message that request carried.
/// Messages after the anchor were appended since the measurement and are not part of it.
/// </summary>
public sealed record PromptPressureMeasurement(int PromptTokens, string? AnchorMessageId);

public interface IPromptPressureStore
{
    PromptPressureMeasurement? GetLastMeasurement(string sessionId);

    int? GetLastPromptTokens(string sessionId) => GetLastMeasurement(sessionId)?.PromptTokens;

    void Record(string sessionId, int promptTokens, string? anchorMessageId = null);

    /// <summary>
    /// Drops the stored measurement for <paramref name="sessionId"/>. Called after a compaction
    /// rewrote the payload and after the context is cleared: the stored value describes a payload
    /// that no longer exists, so keeping it would inflate the next budget back to pre-compaction
    /// levels and make utilization appear not to fall.
    /// </summary>
    void Clear(string sessionId);
}

public sealed class PromptPressureStore : IPromptPressureStore
{
    private readonly ConcurrentDictionary<string, PromptPressureMeasurement> _measurements = new(StringComparer.Ordinal);

    public PromptPressureMeasurement? GetLastMeasurement(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        return _measurements.TryGetValue(sessionId, out var measurement) ? measurement : null;
    }

    public int? GetLastPromptTokens(string sessionId) => GetLastMeasurement(sessionId)?.PromptTokens;

    public void Record(string sessionId, int promptTokens, string? anchorMessageId = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || promptTokens <= 0)
        {
            return;
        }

        // Store the latest actual prompt size so pressure can fall after compaction.
        _measurements[sessionId] = new PromptPressureMeasurement(promptTokens, anchorMessageId);
    }

    public void Clear(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        _measurements.TryRemove(sessionId, out _);
    }
}
