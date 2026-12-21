namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// How much a Computer Use action intrudes on the user's own session, ordered from least to most.
///
/// The numbers are the contract, not a ranking detail: everything that gates, logs or downgrades an
/// action compares against <see cref="Level4WindowTargeted"/> as "safe by default" and only reaches
/// the lower levels through an explicit, recorded decision. The host used to pick a channel from
/// argument shape alone, so a plain click could take the foreground without anyone classifying it as
/// disruptive; session logs show a run that kept calling <c>activate</c> and lost its own frames as a
/// result. Naming the level is what makes that decision auditable and refusable.
/// </summary>
public enum ComputerUseDisturbanceLevel
{
    /// <summary>
    /// System mouse and keyboard queue. Moves the real pointer, needs the target in front, fights the
    /// user for input. Never the default; requires the caller to opt in and the setting to allow it.
    /// </summary>
    Level1SystemInput = 1,

    /// <summary>
    /// Takes the foreground, so the user's current window loses focus. Only justified when the target
    /// genuinely needs to be frontmost and every lower level already failed.
    /// </summary>
    Level2Activate = 2,

    /// <summary>
    /// Changes desktop layout (restores a minimized window) without taking focus. Used only when the
    /// window must be visible and is currently not.
    /// </summary>
    Level3Show = 3,

    /// <summary>
    /// Accessibility-native actions and window-directed posted input. No focus change, no system
    /// pointer movement, no layout change. This is where every action starts.
    /// </summary>
    Level4WindowTargeted = 4
}

/// <summary>
/// Assigns a disturbance level to a Computer Use operation and decides which levels are permitted.
///
/// Kept as pure rules in Core so the host, the tool schema and the tests share one definition; when
/// the schema hides an option the runtime gate must agree, and duplicated tables drift.
/// </summary>
public static class ComputerUseDisturbancePolicy
{
    /// <summary>Stable wire value used in audit records and tool payloads.</summary>
    public static string ToWireValue(ComputerUseDisturbanceLevel level) => level switch
    {
        ComputerUseDisturbanceLevel.Level1SystemInput => "system_input",
        ComputerUseDisturbanceLevel.Level2Activate => "activate",
        ComputerUseDisturbanceLevel.Level3Show => "show",
        ComputerUseDisturbanceLevel.Level4WindowTargeted => "window_targeted",
        _ => "unknown"
    };

    /// <summary>
    /// The level a named cua method runs at. Anything unlisted is treated as window-targeted: the
    /// posted window-directed routes are the default channel, and an unknown method that somehow
    /// reaches execution must not be assumed to be harmless *or* to be privileged.
    /// </summary>
    public static ComputerUseDisturbanceLevel ForMethod(string? method) => method switch
    {
        "activate" => ComputerUseDisturbanceLevel.Level2Activate,
        "show" => ComputerUseDisturbanceLevel.Level3Show,
        _ => ComputerUseDisturbanceLevel.Level4WindowTargeted
    };

    /// <summary>
    /// The level an interaction runs at once its channel is known.
    ///
    /// <paramref name="useSystemInput"/> is the caller's explicit request to drive the real system
    /// queue. It is checked first because it overrides every softer channel: asking for system input
    /// and silently getting posted messages would report a level the operation did not run at.
    /// </summary>
    public static ComputerUseDisturbanceLevel ForInteraction(bool useSystemInput) =>
        useSystemInput
            ? ComputerUseDisturbanceLevel.Level1SystemInput
            : ComputerUseDisturbanceLevel.Level4WindowTargeted;

    /// <summary>
    /// True when <paramref name="level"/> may run under the current settings.
    ///
    /// <para>
    /// <paramref name="blockSystemInput"/> removes only Level 1. Levels 2 and 3 stay available because
    /// they are gated per call by the caller's own escalation, not by a global switch: activating a
    /// window the user approved is a normal part of the task, while taking over the physical keyboard
    /// and mouse is not.
    /// </para>
    /// </summary>
    public static bool IsAllowed(ComputerUseDisturbanceLevel level, bool blockSystemInput) =>
        level != ComputerUseDisturbanceLevel.Level1SystemInput || !blockSystemInput;

    /// <summary>
    /// Whether the tool schema should advertise <c>useSystemInput</c> at all.
    ///
    /// Returning false is the whole point of the option being absent rather than merely rejected: a
    /// parameter the model can see is one it will eventually try, and a refusal costs a round trip
    /// that a missing parameter never costs.
    /// </summary>
    public static bool AdvertisesSystemInput(bool blockSystemInput) => !blockSystemInput;

    /// <summary>
    /// Lowest-disturbance order to retry a failed action in, most preferred first.
    ///
    /// The logs that motivated this policy showed one path retried until the run gave up. Downgrading
    /// means changing the channel, not repeating it, so the order is fixed: try the accessibility
    /// route, then a coordinate click on the window, and only then anything that moves the desktop.
    /// </summary>
    public static IReadOnlyList<ComputerUseDisturbanceLevel> RetryOrder { get; } = new[]
    {
        ComputerUseDisturbanceLevel.Level4WindowTargeted,
        ComputerUseDisturbanceLevel.Level3Show,
        ComputerUseDisturbanceLevel.Level2Activate,
        ComputerUseDisturbanceLevel.Level1SystemInput
    };
}
