namespace Athlon.Agent.Core.Terminal;

/// <summary>Enter key bytes for workspace terminals (VT / ConPTY stdin).</summary>
public static class TerminalEnterEncoding
{
    /// <summary>Carriage return — cooked mode treats CR as Enter (local and remote).</summary>
    public const string CarriageReturn = "\r";

    /// <summary>Legacy alias for <see cref="CarriageReturn"/>.</summary>
    public const string RemoteCarriageReturn = CarriageReturn;

    public static string EnterSequence() => CarriageReturn;
}
