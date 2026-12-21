namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Budget-aware checkpoint triggers. When enabled, compact when total utilization reaches
/// <see cref="TargetUtilization"/> (or Overflow/Force).
/// </summary>
public sealed class DynamicCompactionSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Checkpoint when utilization reaches this band (default 80%).</summary>
    public double TargetUtilization { get; set; } = 0.80;

    public double SafetyMarginRatio { get; set; } = 0.08;

    public int DefaultReservedOutputTokens { get; set; } = 8192;

    /// <summary>
    /// Tokens held back from the history budget beyond the reserved completion output, so a
    /// checkpoint leaves room to actually grow before the next trigger. The trigger is the lower of
    /// <see cref="TargetUtilization"/> of the window and the capacity that remains after this
    /// reservation, which is how deepseek-harness keeps "compact, then still have room to write"
    /// true at every window size.
    ///
    /// <para>Defaults to 8192 rather than the 65536 seen in deepseek-harness: that default targets
    /// 128K+ windows, and taking it verbatim on the default 128K context would leave almost no
    /// history budget. This aligns the <em>structure</em> (two lower bounds), not the number.
    /// </para>
    /// </summary>
    public int HeadroomTokens { get; set; } = 8192;

    public bool EnableUsageCalibration { get; set; } = true;

    public double UsageCalibrationAlpha { get; set; } = 0.15;
}
