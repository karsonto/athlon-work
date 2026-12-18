using System.Diagnostics;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Infrastructure.ComputerUse;

/// <summary>
/// Owns the computer-use helper process. The WPF app keeps the UI thread; UI Automation and Win32
/// input happen here, in a separate process, talking the line protocol from
/// <see cref="Athlon.Agent.CuaProtocol"/> over stdio.
///
/// The helper starts on the first call and is reused until the client is disposed or the process
/// exits, matching dsh's provider lifetime: one helper per host, not one per operation.
/// </summary>
public sealed class CuaHelperClient : IAsyncDisposable
{
    private readonly string _helperPath;
    private readonly ICuaHelperObserver _observer;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private CuaHelperChannel? _channel;
    private CancellationTokenSource? _lifetime;
    private Task? _pump;

    public CuaHelperClient(ICuaHelperObserver? observer = null, string? helperPath = null)
    {
        _observer = observer ?? NullCuaHelperObserver.Instance;
        _helperPath = string.IsNullOrWhiteSpace(helperPath) ? DefaultHelperPath() : helperPath;
    }

    public static string DefaultHelperPath() =>
        Path.Combine(AppContext.BaseDirectory, "Athlon.Agent.CuaHelper.exe");

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Runs one helper call, starting the process on demand.</summary>
    public async Task<CuaHelperOutcome> CallAsync(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var channel = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        return await channel
            .CallAsync(method, parameters, timeout ?? TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CuaHelperChannel> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_channel is not null && IsRunning)
        {
            return _channel;
        }

        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_channel is not null && IsRunning)
            {
                return _channel;
            }

            if (!File.Exists(_helperPath))
            {
                throw new ComputerUseException(
                    "cua.helper_missing",
                    $"Computer-use helper not found at {_helperPath}.",
                    "Rebuild the solution so Athlon.Agent.CuaHelper is copied next to the app.");
            }

            var startInfo = new ProcessStartInfo(_helperPath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var process = Process.Start(startInfo)
                ?? throw new ComputerUseException(
                    "cua.helper_start_failed",
                    "The computer-use helper process did not start.",
                    "Check that the helper executable can run on this machine.");

            _lifetime = new CancellationTokenSource();
            _process = process;
            _channel = new CuaHelperChannel(process.StandardInput, _observer);
            _pump = PumpAsync(process, _channel, _lifetime.Token);
            return _channel;
        }
        finally
        {
            _startGate.Release();
        }
    }

    private static async Task PumpAsync(Process process, CuaHelperChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested
                && await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                await channel.HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // The helper exited; the next call restarts it.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime?.Cancel();

        if (_pump is not null)
        {
            try
            {
                await _pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_process is { HasExited: false })
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
        }

        _process?.Dispose();
        _process = null;
        _channel = null;
        _lifetime?.Dispose();
        _lifetime = null;
        _pump = null;
    }
}
