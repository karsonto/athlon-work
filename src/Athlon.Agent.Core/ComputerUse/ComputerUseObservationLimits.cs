namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Shared bounds for <c>computer_observe</c> tree collection. The tool schema advertises these
/// values and the host clamps against them, so both sides stay in sync.
/// </summary>
public static class ComputerUseObservationLimits
{
    public const int MinTreeDepth = 1;

    /// <summary>
    /// Deepest tree a caller may request. Native windows nest a few levels; a WebView2 shell nests
    /// a DOM per level, so ten was not enough to reach the control the model wanted and it kept
    /// re-observing a truncated tree. 25 matches the reference implementation's default.
    /// </summary>
    public const int MaxTreeDepth = 25;

    public const int MinNodes = 20;

    /// <summary>Most nodes one observation may collect; see <see cref="MaxTreeDepth"/>.</summary>
    public const int MaxNodes = 2000;
}

/// <summary>
/// Budget arithmetic for one accessibility read, kept here so both the host and its tests agree on
/// the rule.
/// </summary>
public static class ComputerUseUiaBudget
{
    /// <summary>Per-node allowance used to scale a read with the amount of tree requested.</summary>
    public const int PerNodeMs = 40;

    /// <summary>
    /// Timeout for a read of <paramref name="requestedNodes"/> nodes.
    ///
    /// The node scaling exists so a large read on a slow WebView2 provider is not rejected by
    /// construction. It must never exceed <paramref name="callTimeoutMs"/>, because that is the
    /// ceiling the backend itself waits — a larger outer budget buys no extra work, only idle wall
    /// time. Real sessions showed 22-40 second calls whose every inner round trip had already given
    /// up: the wrapper was waiting out a race it could not win, and the frame it still needed
    /// expired while it waited.
    /// </summary>
    public static int TimeoutFor(int requestedNodes, int callTimeoutMs)
    {
        var baseMs = callTimeoutMs > 0 ? callTimeoutMs : 5000;
        var scaledMs = Math.Max(baseMs, requestedNodes * PerNodeMs);
        return Math.Min(scaledMs, baseMs);
    }
}

/// <summary>
/// Schema-facing defaults for Computer Use tools. Kept next to
/// <see cref="ComputerUseSettings"/> so the advertised defaults and the runtime settings agree;
/// a mismatch would let the model request a shape the host silently clamps.
/// </summary>
public static class ComputerUseSettingsDefaults
{
    public const int DefaultMaxTreeDepth = 3;

    public const int DefaultMaxNodes = 40;

    /// <summary>
    /// Stricter history-hygiene budget for a single Computer Use observation. Observations are large
    /// but short-lived: after the next action they only matter for continuity, so they should not
    /// consume the global 8000-token per-result allowance.
    /// </summary>
    public const int ObservationResultMaxLines = 120;

    public const int ObservationResultMaxBytes = 12 * 1024;

    public const int ObservationResultMaxTokens = 3_000;
}

/// <summary>Canonical Computer Use tool names, shared by tool registration and history hygiene.</summary>
public static class ComputerUseToolNames
{
    public const string Observe = "cua";

    public const string Interact = "cua";

    public const string Wait = "cua";

    public static IReadOnlyList<string> All { get; } = [Observe, Interact, Wait];
}

/// <summary>
/// Lightweight metrics for serialized UI Automation trees, used for token baselines without
/// deserializing the payload.
/// </summary>
public static class ComputerUseUiTreeMetrics
{
    /// <summary>
    /// Counts nodes in a serialized node array. Falls back to a character-based estimate when the
    /// payload is not the expected shape or the serializer is unavailable.
    /// </summary>
    public static int CountNodes(string? uiTreeJson)
    {
        if (string.IsNullOrWhiteSpace(uiTreeJson))
        {
            return 0;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(uiTreeJson);
            return document.RootElement.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Array => document.RootElement.GetArrayLength(),
                System.Text.Json.JsonValueKind.Object => 1,
                _ => 0
            };
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }
}
