using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static Athlon.Agent.App.Services.Terminal.Pty.PseudoConsoleNative;

namespace Athlon.Agent.App.Services.Terminal.Pty;

/// <summary>Windows ConPTY session with a UTF-8 read loop that feeds agent buffer and UI.</summary>
public sealed class WindowsPseudoConsoleSession : ITerminalPtySession
{
    // ClosePseudoConsole can block forever on older Windows if the output pipe is not drained
    // (or closed) on another thread. Never call it on the UI thread without a timeout.
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan KillWait = TimeSpan.FromMilliseconds(500);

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
    private volatile bool _suppressOutput;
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
                CleanupFailedStartNoLock();
                throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{hr:X8}");
            }

            try
            {
                StartProcess(commandLine, workingDirectory);
            }
            catch
            {
                CleanupFailedStartNoLock();
                throw;
            }

            _readTask = Task.Run(() => ReadLoop());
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
        IntPtr inputWrite;
        IntPtr outputRead;
        IntPtr pseudoConsole;
        IntPtr process;
        IntPtr thread;
        Task? readTask;
        Task? waitTask;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _suppressOutput = true;
            inputWrite = _inputWrite;
            _inputWrite = IntPtr.Zero;
            outputRead = _outputRead;
            // Keep _outputRead visible to ReadLoop until we close it below.
            pseudoConsole = _pseudoConsole;
            _pseudoConsole = IntPtr.Zero;
            process = _process;
            thread = _thread;
            readTask = _readTask;
            waitTask = _waitTask;
        }

        // Stop stdin first so the child sees EOF / CTRL_CLOSE from ClosePseudoConsole next.
        SafeClose(ref inputWrite);

        // ClosePseudoConsole must run off the reader thread and must not block the UI forever.
        // Keep the output pipe open so the existing ReadLoop can drain the final frame.
        var closeTask = pseudoConsole == IntPtr.Zero
            ? Task.CompletedTask
            : Task.Run(() =>
            {
                try
                {
                    ClosePseudoConsole(pseudoConsole);
                }
                catch
                {
                    // Best-effort.
                }
            });

        try
        {
            readTask?.Wait(DrainTimeout);
        }
        catch
        {
            // ignore
        }

        if (!closeTask.Wait(CloseTimeout))
        {
            // Force the reader / ClosePseudoConsole waiters to unblock.
            try
            {
                if (outputRead != IntPtr.Zero)
                {
                    CancelIoEx(outputRead, IntPtr.Zero);
                }
            }
            catch
            {
                // ignore
            }

            SafeClose(ref outputRead);
            lock (_gate)
            {
                _outputRead = IntPtr.Zero;
            }

            try
            {
                closeTask.Wait(KillWait);
            }
            catch
            {
                // ignore
            }
        }
        else
        {
            SafeClose(ref outputRead);
            lock (_gate)
            {
                _outputRead = IntPtr.Zero;
            }
        }

        if (process != IntPtr.Zero)
        {
            try
            {
                if (GetExitCodeProcess(process, out var code) && code == STILL_ACTIVE)
                {
                    TerminateProcess(process, 1);
                    WaitForSingleObject(process, (uint)KillWait.TotalMilliseconds);
                }
            }
            catch
            {
                // ignore
            }
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignore
        }

        try
        {
            waitTask?.Wait(KillWait);
        }
        catch
        {
            // ignore
        }

        SafeClose(ref thread);
        SafeClose(ref process);

        lock (_gate)
        {
            _thread = IntPtr.Zero;
            _process = IntPtr.Zero;
        }

        try
        {
            _cts.Dispose();
        }
        catch
        {
            // ignore
        }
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

    private void ReadLoop()
    {
        var buffer = new byte[4096];
        var charBuffer = new char[4096];
        // Do not exit on CTS — Dispose needs this loop to keep draining until EOF / broken pipe
        // while ClosePseudoConsole runs on another thread.
        while (true)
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

            if (_suppressOutput)
            {
                continue;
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

                if (!_suppressOutput)
                {
                    try
                    {
                        Exited?.Invoke(code);
                    }
                    catch
                    {
                        // ignore
                    }
                }

                return;
            }
        }
    }

    /// <summary>Startup failure path — no reader thread is draining yet.</summary>
    private void CleanupFailedStartNoLock()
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

    private static void SafeClose(ref IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            CloseHandle(handle);
        }
        catch
        {
            // ignore
        }

        handle = IntPtr.Zero;
    }

    private static short Clamp(short value, short min, short max) =>
        value < min ? min : value > max ? max : value;

    private static Exception CreateWin32Exception(string api) =>
        new InvalidOperationException($"{api} failed: 0x{Marshal.GetLastWin32Error():X8}");
}
