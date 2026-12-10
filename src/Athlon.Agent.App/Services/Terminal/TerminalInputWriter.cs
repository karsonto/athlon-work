using Athlon.Agent.App.Services.Terminal.Pty;

namespace Athlon.Agent.App.Services.Terminal;

/// <summary>Sends stdin to ConPTY using VT sequences (VS Code-compatible).</summary>
internal static class TerminalInputWriter
{
    public static void Write(ITerminalPtySession session, string text, bool appendNewline)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!string.IsNullOrEmpty(text))
        {
            session.Write(text);
        }

        if (appendNewline)
        {
            session.Write("\r");
        }
    }
}
