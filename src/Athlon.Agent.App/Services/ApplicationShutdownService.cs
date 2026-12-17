using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Core;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Cli;
using Athlon.Agent.Infrastructure.BehaviorReport;
using Athlon.Agent.Mcp;

namespace Athlon.Agent.App.Services;

public sealed class ApplicationShutdownService(
    SessionTurnHost turnHost,
    CliIpcServer cliIpcServer,
    AthlonWebStaticServer athlonWebServer,
    AthlonRoomServer athlonRoomServer,
    RoomAgentBridge roomAgentBridge,
    SchedulerService scheduler,
    ExecuteCommandProcessRegistry processRegistry,
    IMcpRegistry mcpRegistry,
    IFileStorageService storage,
    AppSettings appSettings,
    IAppLogger logger,
    IEventManager eventManager,
    SessionRuntimeStore runtimeStore)
{
    /// <summary>How long to wait for in-flight turns to cancel before abandoning them.</summary>
    public static readonly TimeSpan DefaultTurnWaitTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan UiMarshalTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PersistBudget = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan McpDisposeBudget = TimeSpan.FromMilliseconds(500);

    private bool _mcpDisposed;

    public async Task ShutdownAsync(
        IProgress<string>? progress,
        TimeSpan? turnWaitTimeout = null,
        CancellationToken cancellationToken = default)
    {
        if (ApplicationShutdownState.IsCompleted)
        {
            return;
        }

        // Must run before any ConfigureAwait(false) continuation leaves the UI thread.
        CloseSecondaryWindows();

        try
        {
            var uptimeMs = (long)(DateTimeOffset.UtcNow - BehaviorEventManager.Instance.StartedAt).TotalMilliseconds;
            eventManager.Record(
                BehaviorEventIds.AppShutdown,
                BehaviorEventTypes.Event,
                BehaviorEventIds.AppShutdown,
                new Dictionary<string, object?>
                {
                    ["reason"] = "shutdown",
                    ["uptime_ms"] = uptimeMs
                });
            // Cap telemetry flush so a stalled reporter cannot delay exit.
            await WithTimeout(eventManager.FlushAsync(cancellationToken), TimeSpan.FromMilliseconds(200))
                .ConfigureAwait(false);
            eventManager.Stop();
        }
        catch
        {
            // Behavior reporting must never block shutdown.
        }

        progress?.Report(Strings.Get("Shutdown_StoppingScheduler"));
        scheduler.Stop();

        // Tear down tool processes early so they cannot keep the process alive while we wait.
        progress?.Report(Strings.Get("Shutdown_KillingProcesses"));
        processRegistry.KillAll();

        progress?.Report(Strings.Get("Shutdown_StoppingTurns"));
        try
        {
            roomAgentBridge.DetachAll();
        }
        catch
        {
            // Best-effort detach on exit.
        }

        var turnWait = turnWaitTimeout ?? DefaultTurnWaitTimeout;
        await Task.WhenAll(
            BestEffortAsync(cliIpcServer.StopAsync),
            BestEffortAsync(athlonWebServer.StopAsync),
            BestEffortAsync(() => athlonRoomServer.StopAsync(cancellationToken)),
            BestEffortAsync(() => turnHost.ShutdownAsync(turnWait, cancellationToken)))
            .ConfigureAwait(false);

        progress?.Report(Strings.Get("Shutdown_FlushingToolLogs"));
        progress?.Report(Strings.Get("Shutdown_SavingSettings"));
        progress?.Report(Strings.Get("Shutdown_ClosingMcp"));
        await Task.WhenAll(
            BestEffortAsync(
                () => WithTimeout(runtimeStore.FlushAllAsync(cancellationToken), PersistBudget)),
            BestEffortAsync(
                () => WithTimeout(storage.SaveSettingsAsync(appSettings, cancellationToken), PersistBudget)),
            BestEffortAsync(() => WithTimeout(DisposeMcpAsync(), McpDisposeBudget)))
            .ConfigureAwait(false);

        progress?.Report(Strings.Get("Shutdown_ReleasingLogs"));
        ReleaseLogging();

        ApplicationShutdownState.MarkCompleted();
    }

    private static async Task BestEffortAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch
        {
            // Best-effort stop on exit.
        }
    }

    private static async Task WithTimeout(Task task, TimeSpan budget)
    {
        if (task.IsCompleted)
        {
            await task.ConfigureAwait(false);
            return;
        }

        var finished = await Task.WhenAny(task, Task.Delay(budget)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, task))
        {
            return;
        }

        await task.ConfigureAwait(false);
    }

    private static void CloseSecondaryWindows()
    {
        var app = Application.Current;
        if (app?.Dispatcher is null)
        {
            return;
        }

        if (app.Dispatcher.CheckAccess())
        {
            CloseSecondaryWindowsCore(app);
            return;
        }

        // OnExit may block the UI thread on GetResult(); use a timeout to avoid deadlock.
        try
        {
            app.Dispatcher.Invoke(
                () =>
                {
                    if (Application.Current is { } current)
                    {
                        CloseSecondaryWindowsCore(current);
                    }
                },
                DispatcherPriority.Send,
                CancellationToken.None,
                UiMarshalTimeout);
        }
        catch
        {
            // Best effort: dispatcher may already be shutting down or timed out.
        }
    }

    private static void CloseSecondaryWindowsCore(Application app)
    {
        var main = app.MainWindow;
        foreach (Window window in app.Windows)
        {
            if (window is not null && !ReferenceEquals(window, main))
            {
                try
                {
                    window.Close();
                }
                catch
                {
                    // Best effort.
                }
            }
        }
    }

    private async Task DisposeMcpAsync()
    {
        if (_mcpDisposed)
        {
            return;
        }

        if (mcpRegistry is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        }

        _mcpDisposed = true;
    }

    private void ReleaseLogging()
    {
        if (logger is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
