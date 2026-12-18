namespace Athlon.Agent.Core.ComputerUse;

public sealed class ComputerUseException : Exception
{
    public ComputerUseException(
        string code,
        string message,
        string hint = "Call cua with method=getState to observe the desktop again.")
        : base(message)
    {
        Code = code;
        Hint = hint;
    }

    public string Code { get; }

    public string Hint { get; }
}
