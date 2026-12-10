using Athlon.Agent.App.Services.Terminal.Pty;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.App.Services.Terminal;

/// <summary>Ring buffer fed by ConPTY output for agent readback.</summary>
public sealed class TerminalOutputBuffer
{
    private const int MaxStoredChars = 256 * 1024;

    private readonly object _gate = new();
    private readonly System.Text.StringBuilder _buffer = new();
    private ITerminalPtySession? _attachedSession;

    public void Attach(ITerminalPtySession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_gate)
        {
            if (ReferenceEquals(_attachedSession, session))
            {
                return;
            }

            DetachCore();
            _attachedSession = session;
            session.OutputReceived += OnOutput;
        }
    }

    public void Detach()
    {
        lock (_gate)
        {
            DetachCore();
        }
    }

    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (_gate)
        {
            _buffer.Append(text);
            TrimToMax();
        }
    }

    public TerminalOutputSnapshot Snapshot(int maxChars)
    {
        if (maxChars <= 0)
        {
            maxChars = 8000;
        }

        lock (_gate)
        {
            var total = _buffer.Length;
            if (total == 0)
            {
                return new TerminalOutputSnapshot(string.Empty, Truncated: false, TotalChars: 0);
            }

            if (total <= maxChars)
            {
                return new TerminalOutputSnapshot(_buffer.ToString(), Truncated: false, TotalChars: total);
            }

            var start = total - maxChars;
            return new TerminalOutputSnapshot(
                _buffer.ToString(start, maxChars),
                Truncated: true,
                TotalChars: total);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _buffer.Clear();
        }
    }

    private void OnOutput(string text) => Append(text);

    private void TrimToMax()
    {
        if (_buffer.Length <= MaxStoredChars)
        {
            return;
        }

        var overflow = _buffer.Length - MaxStoredChars;
        _buffer.Remove(0, overflow);
    }

    private void DetachCore()
    {
        if (_attachedSession is not null)
        {
            try
            {
                _attachedSession.OutputReceived -= OnOutput;
            }
            catch
            {
                // Best-effort detach.
            }
        }

        _attachedSession = null;
    }
}
