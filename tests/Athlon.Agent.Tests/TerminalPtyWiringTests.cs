using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Terminal.Pty;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.Tests;

public sealed class TerminalPtyWiringTests
{
    [Fact]
    public void OutputBuffer_Attach_ReceivesSessionOutput_WithoutUi()
    {
        var session = new FakePtySession();
        var buffer = new TerminalOutputBuffer();
        buffer.Attach(session);

        session.Emit("hello");
        session.Emit(" world");

        var snap = buffer.Snapshot(8000);
        Assert.Equal("hello world", snap.Text);
        Assert.False(snap.Truncated);
        Assert.Equal(11, snap.TotalChars);
    }

    [Fact]
    public void OutputBuffer_Snapshot_TruncatesFromEnd()
    {
        var buffer = new TerminalOutputBuffer();
        buffer.Append(new string('a', 100));
        var snap = buffer.Snapshot(10);
        Assert.Equal(new string('a', 10), snap.Text);
        Assert.True(snap.Truncated);
        Assert.Equal(100, snap.TotalChars);
    }

    [Fact]
    public void InputWriter_AppendsCarriageReturn_InVtMode()
    {
        var session = new FakePtySession();
        TerminalInputWriter.Write(session, "echo hi", appendNewline: true);
        Assert.Equal(["echo hi", "\r"], session.Writes);
    }

    [Fact]
    public void InputWriter_CanWriteWithoutNewline()
    {
        var session = new FakePtySession();
        TerminalInputWriter.Write(session, "partial", appendNewline: false);
        Assert.Equal(["partial"], session.Writes);
    }

    [Fact]
    public void Registry_RegisterAndTryGet_KeepsSessionAndBuffer()
    {
        var tabId = Guid.NewGuid();
        var session = new FakePtySession();
        var buffer = new TerminalOutputBuffer();
        buffer.Attach(session);
        var registry = new TerminalSessionRegistry();

        registry.Register(tabId, session, buffer);
        Assert.True(registry.TryGet(tabId, out var entry));
        Assert.Same(session, entry!.Session);
        Assert.Same(buffer, entry.Buffer);

        session.Emit("boot\r\n");
        Assert.Equal("boot\r\n", entry.Buffer.Snapshot(100).Text);

        registry.Unregister(tabId);
        Assert.False(registry.TryGet(tabId, out _));
        // Buffer stays readable after unregister (agent may still hold tab VM).
        Assert.Equal("boot\r\n", buffer.Snapshot(100).Text);
    }

    [Fact]
    public void EnterEncoding_IsCarriageReturnOnly()
    {
        Assert.Equal("\r", TerminalEnterEncoding.EnterSequence());
        Assert.Equal("\r", TerminalEnterEncoding.CarriageReturn);
        Assert.Equal("\r", TerminalEnterEncoding.RemoteCarriageReturn);
    }

    private sealed class FakePtySession : ITerminalPtySession
    {
        public List<string> Writes { get; } = [];
        public bool IsRunning { get; private set; } = true;

        public event Action<string>? OutputReceived;
        public event Action<int?>? Exited;

        public void Start(string commandLine, string? workingDirectory, short columns, short rows) =>
            IsRunning = true;

        public void Write(string text) => Writes.Add(text);

        public void Write(ReadOnlySpan<byte> utf8) =>
            Writes.Add(System.Text.Encoding.UTF8.GetString(utf8));

        public void Resize(short columns, short rows)
        {
        }

        public void Emit(string text) => OutputReceived?.Invoke(text);

        public void Dispose()
        {
            IsRunning = false;
            Exited?.Invoke(0);
        }
    }
}
