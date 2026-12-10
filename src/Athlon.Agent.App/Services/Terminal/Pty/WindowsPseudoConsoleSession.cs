using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static Athlon.Agent.App.Services.Terminal.Pty.PseudoConsoleNative;
// CreateProcessW requires a mutable command-line buffer.

namespace Athlon.Agent.App.Services.Terminal.Pty;

/// <summary>Windows ConPTY session with a UTF-8 read loop that feeds agent buffer and UI.</summary>
public sealed class WindowsPseudoConsoleSession : ITerminalPtySession
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private IntPtr _pseudoConsole = IntPtr.Zero;
    private IntPtr _inputWrite = IntPtr.Zero;   // we write stdin here
    private IntPtr _outputRead = IntPtr.Zero;  // we read stdout here
    private IntPtr _process = IntPtr.Zero;
    private IntPtr _thread = IntPtr.Zero;
    private Task? _readTask;
    private Task? _waitTask;
    private bool _disposed;
    private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                if (_process == IntPtr.Zero)
                {
                    return false;
                }

                return GetExitCodeProcess(_process, out var code) && code == STILL_ACTIVE;
            }
        }
    }

    public event Action<string>? OutputReceived;

    public event Action<int?>? Exited;

    public void Start(string commandLine, string? workingDirectory, short columns, short rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pseudoConsole != IntPtr.Zero)
            {
                throw new InvalidOperationException("Session already started.");
            }

            columns = Clamp(columns, 1, 500);
            rows = Clamp(rows, 1, 200);

            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                bInheritHandle = 1
            };

            // ConPTY input: host writes to inputWrite; ConPTY reads from inputRead.
            if (!CreatePipe(out var inputRead, out _inputWrite, ref sa, 0))
            {
                throw CreateWin32Exception("CreatePipe(input)");
            }

            // ConPTY output: ConPTY writes to outputWrite; host reads from outputRead.
            if (!CreatePipe(out _outputRead, out var outputWrite, ref sa, 0))
            {
                CloseHandle(inputRead);
                CloseHandle(_inputWrite);
                _inputWrite = IntPtr.Zero;
                throw CreateWin32Exception("CreatePipe(output)");
            }

            var size = new COORD { X = columns, Y = rows };
            var hr = CreatePseudoConsole(size, inputRead, outputWrite, 0, out _pseudoConsole);
            // These ends are duplicated into the ConPTY; close our copies so EOF works later.
            CloseHandle(inputRead);
            CloseHandle(outputWrite);
            if (hr != 0)
            {
                CleanupHandlesNoLock();
                throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{hr:X8}");
            }

            try
            {
                StartProcess(commandLine, workingDirectory);
            }
            catch
            {
                CleanupHandlesNoLock();
                throw;
            }

            _readTask = Task.Run(() => ReadLoop(_cts.Token));
            _waitTask = Task.Run(() => WaitLoop(_cts.Token));
        }
    }

    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        Write(Encoding.UTF8.GetBytes(text));
    }

    public void Write(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return;
        }

        IntPtr handle;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            handle = _inputWrite;
            if (handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Session is not started.");
            }
        }

        var buffer = utf8.ToArray();
        if (!WriteFile(handle, buffer, (uint)buffer.Length, out _, IntPtr.Zero))
        {
            throw CreateWin32Exception("WriteFile");
        }
    }

    public void Resize(short columns, short rows)
    {
        columns = Clamp(columns, 1, 500);
        rows = Clamp(rows, 1, 200);
        IntPtr pc;
        lock (_gate)
        {
            pc = _pseudoConsole;
        }

        if (pc == IntPtr.Zero)
        {
            return;
        }

        var hr = ResizePseudoConsole(pc, new COORD { X = columns, Y = rows });
        if (hr != 0)
        {
            throw new InvalidOperationException($"ResizePseudoConsole failed: 0x{hr:X8}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignore
        }

        CleanupHandlesNoLock();
        _cts.Dispose();
    }

    private void StartProcess(string commandLine, string? workingDirectory)
    {
        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attributeList = Marshal.AllocHGlobal(size);
        try
        {
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
            {
                throw CreateWin32Exception("InitializeProcThreadAttributeList");
            }

            if (!UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                    _pseudoConsole,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                throw CreateWin32Exception("UpdateProcThreadAttribute");
            }

            var startupInfo = new STARTUPINFOEX
            {
                StartupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf<STARTUPINFOEX>()
                },
                lpAttributeList = attributeList
            };

            var cwd = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : null;

            // CreateProcess requires a mutable command-line buffer.
            var cmd = new StringBuilder(commandLine);
            if (!CreateProcessW(
                    null,
                    cmd,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                    IntPtr.Zero,
                    cwd,
                    ref startupInfo,
                    out var processInfo))
            {
                throw CreateWin32Exception("CreateProcessW");
            }

            _process = processInfo.hProcess;
            _thread = processInfo.hThread;
        }
        finally
        {
            DeleteProcThreadAttributeList(attributeList);
            Marshal.FreeHGlobal(attributeList);
        }
    }

    private void ReadLoop(CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var charBuffer = new char[4096];
        while (!cancellationToken.IsCancellationRequested)
        {
            IntPtr handle;
            lock (_gate)
            {
                handle = _outputRead;
            }

            if (handle == IntPtr.Zero)
            {
                break;
            }

            if (!ReadFile(handle, buffer, (uint)buffer.Length, out var read, IntPtr.Zero) || read == 0)
            {
                break;
            }

            var byteCount = (int)read;
            var charCount = _utf8.GetChars(buffer.AsSpan(0, byteCount), charBuffer, flush: false);
            if (charCount <= 0)
            {
                continue;
            }

            var text = new string(charBuffer, 0, charCount);
            try
            {
                OutputReceived?.Invoke(text);
            }
            catch
            {
                // Listener failures must not kill the read loop.
            }
        }
    }

    private void WaitLoop(CancellationToken cancellationToken)
    {
        IntPtr process;
        lock (_gate)
        {
            process = _process;
        }

        if (process == IntPtr.Zero)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            var wait = WaitForSingleObject(process, 200);
            if (wait == WAIT_OBJECT_0)
            {
                int? code = null;
                if (GetExitCodeProcess(process, out var exit))
                {
                    code = unchecked((int)exit);
                }

                try
                {
                    Exited?.Invoke(code);
                }
                catch
                {
                    // ignore
                }

                return;
            }
        }
    }

    private void CleanupHandlesNoLock()
    {
        if (_inputWrite != IntPtr.Zero)
        {
            CloseHandle(_inputWrite);
            _inputWrite = IntPtr.Zero;
        }

        if (_outputRead != IntPtr.Zero)
        {
            CloseHandle(_outputRead);
            _outputRead = IntPtr.Zero;
        }

        if (_pseudoConsole != IntPtr.Zero)
        {
            try
            {
                ClosePseudoConsole(_pseudoConsole);
            }
            catch
            {
                // ignore
            }

            _pseudoConsole = IntPtr.Zero;
        }

        if (_thread != IntPtr.Zero)
        {
            CloseHandle(_thread);
            _thread = IntPtr.Zero;
        }

        if (_process != IntPtr.Zero)
        {
            CloseHandle(_process);
            _process = IntPtr.Zero;
        }
    }

    private static short Clamp(short value, short min, short max) =>
        value < min ? min : value > max ? max : value;

    private static Exception CreateWin32Exception(string api) =>
        new InvalidOperationException($"{api} failed: 0x{Marshal.GetLastWin32Error():X8}");
}
