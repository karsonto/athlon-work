using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Alma-style revisit rules: a cached session paints from resident UI first, then disk
/// reconcile decides whether the first paint can stay.
/// </summary>
internal static class SessionSwitchResidentPaint
{
    public static bool CanPaintFirst(
        bool fastSessionSwitch,
        bool hasCachedSession,
        bool hasResidentUi) =>
        fastSessionSwitch && hasCachedSession && hasResidentUi;

    public static bool CanSkipHydrate(
        bool snapshotRestored,
        bool sessionRunning,
        IReadOnlyList<ChatMessage>? residentDisplay,
        IReadOnlyList<ChatMessage>? loadedDisplay) =>
        snapshotRestored
        && !sessionRunning
        && SessionDisplayEquivalence.AreEquivalent(residentDisplay, loadedDisplay);
}
