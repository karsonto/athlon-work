using System.Runtime.InteropServices;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Holds a Windows execution-state request for the whole app lifetime so the machine does not
/// idle-sleep (optionally: does not power off the display either) while Athlon is running.
/// </summary>
/// <remarks>
/// <para>
/// This complements <see cref="SystemKeepAwakeHelper"/>, which only covers the lifetime of a single
/// scheduled task. Both are independent: the request is per thread, so a second thread asserting the
/// same flags is harmless.
/// </para>
/// <para>
/// Requests can only stop the machine <em>entering</em> sleep. They cannot wake it, and they cannot
/// override a lid-close policy — that one needs an administrator-level power scheme write, see
/// <see cref="PowerSettings.PreventSleepOnLidClose"/>.
/// </para>
/// </remarks>
public sealed class KeepAwakeService : IDisposable
{
    private const uint EsContinuous = 0x8000_0000;
    private const uint EsSystemRequired = 0x0000_0001;
    private const uint EsDisplayRequired = 0x0000_0002;

    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;

    /// <summary>Lid-switch action value meaning "do nothing" (stay awake).</summary>
    private const uint LidActionDoNothing = 0;

    // SUB_BUTTONS / LIDACTION — the power-setting pair that controls what closing the lid does.
    private static readonly Guid SubButtonsGroup = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid LidActionSetting = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    /// <summary>
    /// A continuous request already covers the thread, but re-asserting keeps it alive across
    /// failed first calls (locked session, policy change) and costs almost nothing.
    /// </summary>
    private static readonly TimeSpan ReassertInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StopJoinTimeout = TimeSpan.FromSeconds(2);

    private readonly IAppLogger _logger;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stopSignal = new(false);

    private Thread? _thread;
    private uint _activeFlags;
    private bool _lidRequested;
    private bool _lidOverrideActive;
    private bool _savedLidAcKnown;
    private uint _savedLidAcIndex;
    private string? _lidError;
    private bool _disposed;

    public KeepAwakeService(IAppLogger logger)
    {
        _logger = logger.ForContext("KeepAwakeService");
    }

    /// <summary>True while an execution-state request is held.</summary>
    public bool IsKeepingAwake
    {
        get
        {
            lock (_gate)
            {
                return _activeFlags != 0;
            }
        }
    }

    /// <summary>True while the lid-close action is overridden to "do nothing".</summary>
    public bool IsLidOverrideActive
    {
        get
        {
            lock (_gate)
            {
                return _lidOverrideActive;
            }
        }
    }

    /// <summary>
    /// Why the lid override could not be applied (usually a missing administrator elevation), or
    /// <c>null</c> when it is active or not requested.
    /// </summary>
    public string? LidOverrideError
    {
        get
        {
            lock (_gate)
            {
                return _lidError;
            }
        }
    }

    /// <summary>
    /// Reconciles the current execution-state request and lid policy with <paramref name="settings"/>.
    /// Safe to call on every settings change; only actual transitions touch the OS.
    /// </summary>
    public void Apply(PowerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var wantSystem = settings.KeepAwakeWhileRunning;
            var wantDisplay = wantSystem && settings.KeepDisplayOn;
            var wantLid = wantSystem && settings.PreventSleepOnLidClose;

            var flags = wantSystem
                ? EsSystemRequired | (wantDisplay ? EsDisplayRequired : 0u)
                : 0u;

            SetExecutionFlags(flags);
            ApplyLidOverride(wantLid);
        }
    }

    private void SetExecutionFlags(uint flags)
    {
        if (flags == _activeFlags)
        {
            return;
        }

        StopThread();

        if (flags != 0)
        {
            StartThread(flags);
        }

        _activeFlags = flags;
    }

    private void StartThread(uint flags)
    {
        _stopSignal.Reset();
        _thread = new Thread(() => Run(flags))
        {
            IsBackground = true,
            Name = "Athlon.KeepAwake"
        };
        _thread.Start();
    }

    private void Run(uint flags)
    {
        // SetThreadExecutionState is thread-scoped: the ES_CONTINUOUS request belongs to this
        // thread and only this thread can drop it, so the whole lifetime lives here.
        if (!TrySetExecutionState(flags))
        {
            _logger.Warning("Keep-awake request failed (flags={Flags})", flags);
            return;
        }

        _logger.Information("Keep-awake request held (flags={Flags})", flags);

        try
        {
            while (!_stopSignal.Wait(ReassertInterval))
            {
                TrySetExecutionState(flags);
            }
        }
        finally
        {
            // Dropping ES_SYSTEM_REQUIRED / ES_DISPLAY_REQUIRED must happen on this same thread.
            SetThreadExecutionState(EsContinuous);
            _logger.Information("Keep-awake request released");
        }
    }

    private void StopThread()
    {
        var thread = _thread;
        if (thread is null)
        {
            return;
        }

        _thread = null;
        _stopSignal.Set();
        thread.Join(StopJoinTimeout);
        _stopSignal.Reset();
    }

    private static bool TrySetExecutionState(uint flags)
    {
        try
        {
            return SetThreadExecutionState(EsContinuous | flags) != 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Switching the active scheme's lid-close action needs elevation. Failures are recorded in
    /// <see cref="LidOverrideError"/> so the settings page can explain the missing privilege
    /// instead of the toggle silently doing nothing.
    /// </summary>
    private void ApplyLidOverride(bool wanted)
    {
        if (wanted == _lidRequested)
        {
            return;
        }

        _lidRequested = wanted;

        if (wanted)
        {
            EnableLidOverride();
        }
        else
        {
            RestoreLidOverride();
        }
    }

    private void EnableLidOverride()
    {
        try
        {
            if (!TryGetActiveScheme(out var scheme))
            {
                _lidError = "无法读取当前电源方案";
                _logger.Warning("Lid override skipped: active power scheme unavailable");
                return;
            }

            // Local copies: the P/Invokes take the GUIDs by ref, which a static readonly field
            // cannot satisfy without Unsafe trickery.
            var subButtons = SubButtonsGroup;
            var lidAction = LidActionSetting;

            var status = PowerReadACValueIndex(
                IntPtr.Zero,
                ref scheme,
                ref subButtons,
                ref lidAction,
                out var current);

            if (status != ErrorSuccess)
            {
                _lidError = DescribeError(status, "读取合盖动作");
                _logger.Warning("Lid override read failed ({Status})", status);
                return;
            }

            if (current == LidActionDoNothing)
            {
                // Already "do nothing": nothing to save, and nothing to restore on exit.
                _savedLidAcKnown = false;
                _lidOverrideActive = false;
                _lidError = null;
                _logger.Information("Lid override not needed: lid-close action already do-nothing");
                return;
            }

            var write = PowerWriteACValueIndex(
                IntPtr.Zero,
                ref scheme,
                ref subButtons,
                ref lidAction,
                LidActionDoNothing);

            if (write != ErrorSuccess)
            {
                _savedLidAcKnown = false;
                _lidError = DescribeError(write, "写入合盖动作");
                _logger.Warning("Lid override write failed ({Status})", write);
                return;
            }

            PowerSetActiveScheme(IntPtr.Zero, ref scheme);

            _savedLidAcIndex = current;
            _savedLidAcKnown = true;
            _lidOverrideActive = true;
            _lidError = null;
            _logger.Information("Lid override applied (previous AC index {Previous})", current);
        }
        catch (Exception ex)
        {
            _lidOverrideActive = false;
            _savedLidAcKnown = false;
            _lidError = ex.Message;
            _logger.Warning("Lid override failed: {Message}", ex.Message);
        }
    }

    private void RestoreLidOverride()
    {
        if (!_lidOverrideActive)
        {
            return;
        }

        var previous = _savedLidAcIndex;
        var known = _savedLidAcKnown;

        _lidOverrideActive = false;
        _savedLidAcKnown = false;

        if (!known)
        {
            return;
        }

        try
        {
            if (!TryGetActiveScheme(out var scheme))
            {
                return;
            }

            var subButtons = SubButtonsGroup;
            var lidAction = LidActionSetting;

            var write = PowerWriteACValueIndex(
                IntPtr.Zero,
                ref scheme,
                ref subButtons,
                ref lidAction,
                previous);

            if (write != ErrorSuccess)
            {
                _logger.Warning("Lid restore failed ({Status})", write);
                return;
            }

            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            _logger.Information("Lid-close action restored to {Previous}", previous);
        }
        catch (Exception ex)
        {
            _logger.Warning("Lid restore failed: {Message}", ex.Message);
        }
    }

    private static bool TryGetActiveScheme(out Guid scheme)
    {
        scheme = Guid.Empty;

        var status = PowerGetActiveScheme(IntPtr.Zero, out var buffer);
        if (status != ErrorSuccess || buffer == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            scheme = Marshal.PtrToStructure<Guid>(buffer);
        }
        finally
        {
            LocalFree(buffer);
        }

        return scheme != Guid.Empty;
    }

    private static string DescribeError(uint status, string action) =>
        status == ErrorAccessDenied
            ? $"{action}需要管理员权限（请以管理员身份启动 Athlon）"
            : $"{action}失败（Win32 {status}）";

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // Restore the user's power scheme before dropping the request so an abnormal exit
            // does not leave the machine permanently unable to sleep on lid close.
            ApplyLidOverride(false);
            SetExecutionFlags(0);
        }

        _stopSignal.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
