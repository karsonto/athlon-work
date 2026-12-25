using System.Windows;
using Athlon.Agent.App.Licensing;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.App.Services.SlashCommands;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.Cli;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.BehaviorReport;
using Athlon.Agent.Infrastructure.Cli;
using Athlon.Agent.Infrastructure.Sso;
using Athlon.Agent.Infrastructure.SubAgents;
using Athlon.Agent.Mcp;
using Microsoft.Extensions.DependencyInjection;

namespace Athlon.Agent.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    internal ServiceProvider? Services => _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        UnhandledExceptionObserver.Configure(ReportUnhandled);
        UnhandledExceptionObserver.RegisterProcessHooks();
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        StartupTrace("OnStartup entered");
        base.OnStartup(e);
        AppThemeManager.Apply(AppThemeKind.Dark);
        // License activation runs before MainWindow exists; default OnLastWindowClose would
        // shut down the app when the modal dialog closes.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var startupSettings = AppSettingsLoader.Load();
            AppCultureManager.ApplyFromSettings(startupSettings.Ui);
            StartupTrace($"Culture applied: {AppCultureManager.Current.Name}");

            StartupUpdateGate.CheckBeforeStartupGates(startupSettings);
            StartupTrace("Startup update gate passed");

            if (startupSettings.Sso.Enabled)
            {
                if (!ImpSsoStartupGate.EnsureAuthenticated(startupSettings.Sso))
                {
                    Shutdown(-1);
                    return;
                }

                StartupTrace("SSO gate passed");
            }

            if (!LicenseStartupGate.EnsureLicensed())
            {
                Shutdown(-1);
                return;
            }

            StartupTrace("License gate passed");

            var services = new ServiceCollection();
            StartupTrace("ServiceCollection created");
            services.AddAthlonInfrastructure(
                productName: Athlon.Agent.App.Services.AppVersionInfo.ProductName,
                productVersion: Athlon.Agent.App.Services.AppVersionInfo.VersionDisplay,
                productFileVersion: Athlon.Agent.App.Services.AppVersionInfo.FileVersion);
            StartupTrace("Infrastructure registered");
            services.AddSingleton(sp => new SessionUiCache(
                System.Windows.Threading.Dispatcher.CurrentDispatcher,
                sp.GetRequiredService<AppSettings>(),
                replayCache: sp.GetRequiredService<ChatReplaySnapshotCache>(),
                subAgentRuns: sp.GetRequiredService<ISubAgentRunControl>()));
            services.AddSingleton<ChatReplaySnapshotCache>();
            services.AddSingleton<SessionTurnHost>();
            services.AddSingleton<IDesktopSessionRunProbe>(sp =>
                new SessionTurnHostRunProbe(sp.GetRequiredService<SessionTurnHost>()));
            services.AddSingleton<QueuedTurnPresenter>();
            services.AddSingleton<ComposerAtCompletionService>();
            services.AddSingleton<ComposerUiStateStore>();
            services.AddSingleton<IComposerSlashCommand, CompactSlashCommand>();
            services.AddSingleton<IComposerSlashCommand, ClearSlashCommand>();
            services.AddSingleton<IComposerSlashCommandRegistry>(sp =>
                new ComposerSlashCommandRegistry(sp.GetServices<IComposerSlashCommand>()));
            services.AddSingleton<ComposerSlashCommandExecutor>();
            services.AddSingleton<SchedulerService>();
            services.AddSingleton<KeepAwakeService>();
            services.AddSingleton<ApplicationShutdownService>();
            services.AddSingleton<AppUpdateService>();
            services.AddSingleton<ClipboardImageAttachmentReader>();
            services.AddAthlonViewModels();
            services.AddSingleton<ISubAgentCardSink, ChatSubAgentCardSink>();
            _services = services.BuildServiceProvider();
            StartupTrace("ServiceProvider built");
            SessionSwitchProfiler.Initialize(
                _services.GetService<IAppLogger>(),
                _services.GetService<Athlon.Agent.Core.RuntimeDiagnostics.IRuntimeDiagnosticEventSink>());
            SessionSwitchHotspotProfiler.Initialize();
            ChatRenderTrace.Initialize(_services.GetService<IAppLogger>());
            _services.GetRequiredService<SubAgentCompletionContinuationService>();
            var commandRegistry = _services.GetRequiredService<BackgroundCommandRegistry>();
            commandRegistry.SetNotifier(_services.GetRequiredService<IBackgroundCommandCompletionNotifier>());
            _services.GetRequiredService<BackgroundCommandContinuationService>();
            _services.GetRequiredService<PlanExecutionContinuationService>();

            if (startupSettings.SubAgent.Enabled)
            {
                _services.GetRequiredService<SubAgentBackgroundExecutor>().Start();
                StartupTrace("SubAgentBackgroundExecutor started");
            }

            // Schedule page UI is gone; keep the background executor for existing tasks.
            _services.GetRequiredService<SchedulerService>().Start();
            StartupTrace("SchedulerService started");

            var settings = _services.GetRequiredService<AppSettings>();
            AppCultureManager.ApplyFromSettings(settings.Ui);
            AppThemeManager.ApplyFromSettings(settings.Ui);
            // Hold the machine awake for the whole process lifetime when the user asked for it.
            // Disposed with the ServiceProvider in OnExit, which restores the lid-close policy.
            _services.GetRequiredService<KeepAwakeService>().Apply(settings.Power);
            _services.GetRequiredService<ChatReplaySnapshotCache>().Enabled =
                settings.Ui.FastSessionSwitch && settings.Ui.CacheReplayEvents;
            StartupTrace($"Theme applied: {AppThemeManager.CurrentKind}");

            StartupTrace("Resolving MainWindow...");
            MainWindow = _services.GetRequiredService<MainWindow>();
            StartupTrace("MainWindow resolved");
            MainWindow.Show();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            StartupTrace("MainWindow shown");

            StartCliIpc(_services);
            StartBehaviorReporting(_services);
        }
        catch (Exception exception)
        {
            StartupTrace(exception.ToString());
            MessageBox.Show(
                exception.ToString(),
                Strings.Get("Startup_FailedTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StartupTrace($"OnExit {e.ApplicationExitCode}");
        try
        {
            if (!ApplicationShutdownState.IsCompleted
                && _services?.GetService<ApplicationShutdownService>() is { } shutdownService)
            {
                shutdownService
                    .ShutdownAsync(progress: null, turnWaitTimeout: ApplicationShutdownService.DefaultTurnWaitTimeout)
                    .GetAwaiter()
                    .GetResult();
            }
        }
        catch (Exception ex)
        {
            StartupTrace($"OnExit cleanup failed: {ex}");
        }

        if (_services is not null)
        {
            _services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.OnExit(e);
    }

    internal static void StartupTrace(string message)
    {
        if (Current is App { _services: { } services }
            && services.GetService<IAppLogger>() is { } logger)
        {
            logger.ForContext("Startup").Information("{StartupMessage}", message);
            return;
        }

        System.Diagnostics.Trace.WriteLine($"[Startup] {AppTimeZone.Now:O} {message}");
    }

    private static void ReportUnhandled(string message, Exception? exception)
    {
        try
        {
            if (Current is App { _services: { } services }
                && services.GetService<IAppLogger>() is { } logger)
            {
                var unhandled = logger.ForContext("Unhandled");
                if (exception is null)
                {
                    unhandled.Warning("{Message}", message);
                }
                else
                {
                    unhandled.Error(exception, "{Message}", message);
                }

                return;
            }
        }
        catch
        {
            // Fall through to StartupTrace.
        }

        StartupTrace(message);
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        UnhandledExceptionObserver.Report("Dispatcher", e.Exception);
        if (_services?.GetService<IShellErrorPresenter>() is { } presenter
            && RecoverableException.IsRecoverable(e.Exception))
        {
            // Recoverable command/network faults: keep the process alive and offer Dismiss.
            // Resume is attached when AsyncCommandFaultWatcher or turn-failure paths report
            // with an explicit retry callback.
            e.Handled = true;
            try
            {
                presenter.Show(e.Exception);
            }
            catch (Exception showError)
            {
                StartupTrace($"Recoverable error banner failed: {showError.Message}");
            }

            return;
        }

        // Fatal / unknown: do not set Handled — a half-updated UI is worse than a crash report.
    }

    private static void StartCliIpc(ServiceProvider services)
    {
        try
        {
            services.GetRequiredService<CliIpcServer>().StartAsync().GetAwaiter().GetResult();
            StartupTrace("CLI IPC started");
        }
        catch (Exception ex)
        {
            StartupTrace($"CLI IPC start failed: {ex}");
        }
    }

    private static void StartBehaviorReporting(ServiceProvider services)
    {
        try
        {
            var eventManager = services.GetRequiredService<IEventManager>();
            eventManager.Start();
            eventManager.Record(
                BehaviorEventIds.AppStart,
                BehaviorEventTypes.Event,
                BehaviorEventIds.AppStart,
                new Dictionary<string, object?>
                {
                    ["sso_skipped"] =
#if DEBUG
                        string.Equals(
                            Environment.GetEnvironmentVariable("ATHLON_SKIP_SSO"),
                            "1",
                            StringComparison.Ordinal)
#else
                        false
#endif
                });
        }
        catch (Exception ex)
        {
            StartupTrace($"Behavior reporting start failed: {ex.Message}");
        }
    }
}

