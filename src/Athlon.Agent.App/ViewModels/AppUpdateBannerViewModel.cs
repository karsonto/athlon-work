using System.Windows.Threading;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

/// <summary>Cursor-style update pill + Software Update dialog (no What's New).</summary>
public sealed partial class AppUpdateBannerViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(3);
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(4);

    private readonly AppUpdateService _updateService;
    private readonly ILocalizationService _loc;
    private readonly Action<string, ShellToastKind> _showToast;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _checkCts;
    private CancellationTokenSource? _downloadCts;
    private Task? _downloadTask;
    private AppUpdateQuietResult? _pending;
    private bool _dismissedThisSession;
    private bool _started;
    private bool _disposed;
    private bool _downloadReady;

    public AppUpdateBannerViewModel(
        AppUpdateService updateService,
        ILocalizationService localization,
        Action<string, ShellToastKind> showToast)
    {
        _updateService = updateService;
        _loc = localization;
        _showToast = showToast;
        _timer = new DispatcherTimer { Interval = CheckInterval };
        _timer.Tick += OnTimerTick;
    }

    [ObservableProperty]
    private bool isUpdateBannerVisible;

    [ObservableProperty]
    private bool isUpdateDialogVisible;

    [ObservableProperty]
    private string updateBannerText = string.Empty;

    [ObservableProperty]
    private bool isInstallingUpdate;

    [ObservableProperty]
    private string currentVersion = string.Empty;

    [ObservableProperty]
    private string targetVersion = string.Empty;

    /// <summary>available | downloading | ready | applying | failed</summary>
    [ObservableProperty]
    private string updateStatus = "available";

    [ObservableProperty]
    private int downloadProgress;

    [ObservableProperty]
    private string statusMessage = string.Empty;

    public bool CanInstallUpdate => !IsInstallingUpdate && _pending is not null;

    public bool HasPendingUpdate => _pending is not null;

    public bool CanRestartNow =>
        _pending is not null
        && !IsInstallingUpdate
        && (UpdateStatus is "available" or "ready" or "failed" or "downloading");

    partial void OnIsUpdateBannerVisibleChanged(bool value) =>
        InstallUpdateCommand.NotifyCanExecuteChanged();

    partial void OnIsInstallingUpdateChanged(bool value)
    {
        InstallUpdateCommand.NotifyCanExecuteChanged();
        InstallUpdateFromMenuCommand.NotifyCanExecuteChanged();
        RestartNowCommand.NotifyCanExecuteChanged();
        SkipThisVersionCommand.NotifyCanExecuteChanged();
        LaterCommand.NotifyCanExecuteChanged();
        OpenUpdateDialogCommand.NotifyCanExecuteChanged();
    }

    partial void OnUpdateStatusChanged(string value) =>
        RestartNowCommand.NotifyCanExecuteChanged();

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

#if DEBUG
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(AppUpdateCoordinator.UpdateUrlEnvironmentVariable)))
        {
            App.StartupTrace("Update banner polling skipped in DEBUG without ATHLON_UPDATE_URL.");
            return;
        }
#endif

        _started = true;
        _ = RunQuietCheckAsync(InitialDelay);
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _checkCts?.Cancel();
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    private void OpenUpdateDialog()
    {
        if (_pending is null)
        {
            return;
        }

        IsUpdateDialogVisible = true;
        if (!_downloadReady)
        {
            _ = EnsureDownloadAsync();
        }
    }

    [RelayCommand]
    private void DismissUpdateBanner()
    {
        Later();
    }

    [RelayCommand(CanExecute = nameof(CanLater))]
    private void Later()
    {
        _dismissedThisSession = true;
        IsUpdateBannerVisible = false;
        IsUpdateDialogVisible = false;
        CancelDownload();
    }

    private bool CanLater => !IsInstallingUpdate;

    [RelayCommand(CanExecute = nameof(CanSkip), FlowExceptionsToTaskScheduler = true)]
    private async Task SkipThisVersionAsync()
    {
        if (_pending is null || IsInstallingUpdate)
        {
            return;
        }

        var version = _pending.Version;
        CancelDownload();
        try
        {
            await _updateService.SkipVersionAsync(version).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Update skip failed: {ex.Message}");
        }

        ClearPending();
        _dismissedThisSession = true;
        IsUpdateBannerVisible = false;
        IsUpdateDialogVisible = false;
    }

    private bool CanSkip => _pending is not null && !IsInstallingUpdate;

    [RelayCommand(CanExecute = nameof(CanRestartNow), FlowExceptionsToTaskScheduler = true)]
    private async Task RestartNowAsync()
    {
        if (_pending is null || IsInstallingUpdate)
        {
            return;
        }

        IsInstallingUpdate = true;
        try
        {
            if (!_downloadReady)
            {
                await EnsureDownloadAsync().ConfigureAwait(true);
                if (!_downloadReady || _pending is null)
                {
                    IsInstallingUpdate = false;
                    return;
                }
            }

            SetStatus("applying", 100, _loc["Update_Applying"]);
            var version = _pending.Version;
            var toastTitle = _loc.Format(
                "Update_WindowsToastTitle",
                AppVersionInfo.ProductName,
                version);
            var toastBody = _loc.Format("Update_WindowsToastBody", AppVersionInfo.ProductName);
            WindowsAppToast.ShowUpdateApplying(toastTitle, toastBody);
            _showToast(_loc["Update_Applying"], ShellToastKind.Info);
            // Give the Action Center toast a moment to appear before the process exits.
            await Task.Delay(400).ConfigureAwait(true);
            _updateService.ApplyRestart(_pending);
        }
        catch (Exception ex)
        {
            IsInstallingUpdate = false;
            SetStatus("failed", DownloadProgress, _loc.Format("Update_InstallFailed", ex.Message));
            App.StartupTrace($"Update apply failed: {ex.Message}");
            _showToast(_loc.Format("Update_InstallFailed", ex.Message), ShellToastKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate), FlowExceptionsToTaskScheduler = true)]
    private async Task InstallUpdateAsync()
    {
        OpenUpdateDialog();
        await RestartNowAsync().ConfigureAwait(true);
    }

    /// <summary>Help / Settings: check for updates; open dialog when available.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallUpdateFromMenu), FlowExceptionsToTaskScheduler = true)]
    private async Task InstallUpdateFromMenuAsync()
    {
        if (IsInstallingUpdate)
        {
            return;
        }

        if (_pending is null)
        {
            try
            {
                var result = await _updateService.CheckQuietAsync().ConfigureAwait(true);
                if (result is null)
                {
                    _showToast(_loc["Update_UpToDate"], ShellToastKind.Info);
                    return;
                }

                SetPendingUpdate(result, showUi: true);
            }
            catch (Exception ex)
            {
                App.StartupTrace($"Update menu check failed: {ex.Message}");
                _showToast(_loc["Update_UpToDate"], ShellToastKind.Info);
                return;
            }
        }

        OpenUpdateDialog();
    }

    private bool CanInstallUpdateFromMenu => !IsInstallingUpdate;

    private void SetPendingUpdate(AppUpdateQuietResult result, bool showUi)
    {
        _pending = result;
        _downloadReady = false;
        CurrentVersion = AppVersionInfo.VersionDisplay;
        TargetVersion = result.Version;
        UpdateBannerText = string.IsNullOrWhiteSpace(result.Version)
            ? _loc["Update_BannerTitle"]
            : _loc.Format("Update_BannerTitleWithVersion", result.Version);
        SetStatus("available", 0, string.Empty);

        if (showUi)
        {
            IsUpdateBannerVisible = true;
            IsUpdateDialogVisible = true;
            _ = EnsureDownloadAsync();
        }

        OnPropertyChanged(nameof(HasPendingUpdate));
        InstallUpdateCommand.NotifyCanExecuteChanged();
        RestartNowCommand.NotifyCanExecuteChanged();
        SkipThisVersionCommand.NotifyCanExecuteChanged();
    }

    private Task EnsureDownloadAsync()
    {
        if (_downloadReady)
        {
            return Task.CompletedTask;
        }

        if (_downloadTask is { IsCompleted: false })
        {
            return _downloadTask;
        }

        _downloadTask = StartDownloadAsync();
        return _downloadTask;
    }

    private async Task StartDownloadAsync()
    {
        if (_pending is null || _downloadReady)
        {
            return;
        }

        CancelDownload(disposeOnly: true);
        _downloadCts = new CancellationTokenSource();
        var token = _downloadCts.Token;
        var pending = _pending;

        SetStatus("downloading", 0, _loc["Update_Downloading"]);
        try
        {
            await _updateService.DownloadAsync(
                    pending,
                    progress =>
                    {
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        SetStatus(
                            "downloading",
                            Math.Clamp(progress, 0, 100),
                            _loc.Format("Update_DownloadingProgress", progress));
                    },
                    token)
                .ConfigureAwait(true);

            if (token.IsCancellationRequested || !ReferenceEquals(_pending, pending))
            {
                return;
            }

            _downloadReady = true;
            SetStatus("ready", 100, _loc["Update_DownloadComplete"]);
        }
        catch (OperationCanceledException)
        {
            // cancelled by Later / Skip
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            _downloadReady = false;
            SetStatus("failed", DownloadProgress, _loc.Format("Update_InstallFailed", ex.Message));
            App.StartupTrace($"Update download failed: {ex.Message}");
        }
    }

    private void SetStatus(string status, int progress, string message)
    {
        UpdateStatus = status;
        DownloadProgress = progress;
        StatusMessage = message;
    }

    private void CancelDownload(bool disposeOnly = false)
    {
        if (!disposeOnly)
        {
            try
            {
                _downloadCts?.Cancel();
            }
            catch
            {
                // ignore
            }
        }

        _downloadCts?.Dispose();
        _downloadCts = null;
        if (!disposeOnly)
        {
            _downloadTask = null;
        }
    }

    private void ClearPending()
    {
        CancelDownload();
        _pending = null;
        _downloadReady = false;
        _downloadTask = null;
        TargetVersion = string.Empty;
        SetStatus("available", 0, string.Empty);
        OnPropertyChanged(nameof(HasPendingUpdate));
        InstallUpdateCommand.NotifyCanExecuteChanged();
        RestartNowCommand.NotifyCanExecuteChanged();
        SkipThisVersionCommand.NotifyCanExecuteChanged();
    }

    private void OnTimerTick(object? sender, EventArgs e) =>
        _ = RunQuietCheckAsync(TimeSpan.Zero);

    private async Task RunQuietCheckAsync(TimeSpan delay)
    {
        if (_disposed || _dismissedThisSession)
        {
            return;
        }

        _checkCts?.Cancel();
        _checkCts?.Dispose();
        _checkCts = new CancellationTokenSource();
        var token = _checkCts.Token;

        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token).ConfigureAwait(true);
            }

            if (_dismissedThisSession || token.IsCancellationRequested)
            {
                return;
            }

            var result = await _updateService.CheckQuietAsync(token).ConfigureAwait(true);
            if (_dismissedThisSession || token.IsCancellationRequested)
            {
                return;
            }

            if (result is null)
            {
                return;
            }

            SetPendingUpdate(result, showUi: true);
        }
        catch (OperationCanceledException)
        {
            // superseded or stopped
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Update banner check failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _timer.Tick -= OnTimerTick;
        _checkCts?.Dispose();
        _checkCts = null;
        _downloadCts?.Dispose();
        _downloadCts = null;
    }
}
