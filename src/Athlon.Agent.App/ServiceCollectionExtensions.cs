using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Audio;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.Services.Speech;

using Athlon.Agent.App.ViewModels;

using Athlon.Agent.Core;

using Athlon.Agent.Core.Harness;

using Athlon.Agent.Core.Knowledge;

using Athlon.Agent.Core.Plan;

using Athlon.Agent.Core.Sso;

using Athlon.Agent.Core.Storage;

using Athlon.Agent.Core.SubAgents;

using Athlon.Agent.Core.Teams;

using Athlon.Agent.Infrastructure;

using Athlon.Agent.Skills;

using Microsoft.Extensions.DependencyInjection;



namespace Athlon.Agent.App;



public static class ServiceCollectionExtensions
{
    /// <summary>
    /// True when Computer Use should drive UI Automation and input through the helper process:
    /// enabled in settings <em>and</em> the helper binary was shipped next to the app. Both conditions
    /// matter — the setting alone would turn a missing deployment into a hard failure instead of the
    /// in-process fallback.
    /// </summary>
    internal static bool HasComputerUseHelper(IServiceProvider sp) =>
        sp.GetRequiredService<AppSettings>().ComputerUse.UseHelperBackend
        && System.IO.File.Exists(
            Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient.DefaultHelperPath());


    public static IServiceCollection AddAthlonViewModels(this IServiceCollection services)

    {

        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton<IUserNotifier, UserNotifier>();
        services.AddSingleton<ShellErrorBannerViewModel>();
        services.AddSingleton<IShellErrorPresenter>(sp => sp.GetRequiredService<ShellErrorBannerViewModel>());
        services.AddSingleton<AsyncCommandFaultWatcher>();
        services.AddSingleton<ITaskPlanCompletionNotifier, TaskPlanCompletionNotifier>();
        services.AddSingleton<IChatScrollService, ChatScrollService>();
        services.AddSingleton<ISpeechToTextService, SystemSpeechToTextService>();
        // Read-aloud: the player owns the output device, the controller owns the synthesis loop.
        services.AddSingleton<IPcmAudioPlayer, PcmAudioPlayer>();
        services.AddSingleton<ChatTtsController>();
        services.AddSingleton<MainWindowShutdownCoordinator>();

        services.AddSingleton<ComposerCoordinator>();

        services.AddSingleton<SessionHistoryCoordinator>();

        services.AddSingleton<SshWorkspaceTransferService>();
        services.AddSingleton<PlanSurfaceCoordinator>();
        services.AddSingleton<SshWorkspaceCoordinator>();

        services.AddSingleton<SessionNavigationStore>();
        services.AddSingleton<SessionRuntimeStore>();
        // Display cache only — history commits go through SessionSurfaceAccess / events.jsonl.
        services.AddSingleton<IConversationTranscriptWriter>(sp =>
            sp.GetRequiredService<SessionRuntimeStore>());
        services.AddSingleton<SessionSurfaceService>();

        services.AddSingleton<ApiKeySecretMigrationService>();

        services.AddSingleton(sp => new LayoutCoordinator(

            sp.GetRequiredService<IFileStorageService>(),

            sp.GetRequiredService<AppSettings>()));

        services.AddSingleton(sp => new NavigationCoordinator(

            sp.GetRequiredService<AppSettings>(),

            sp.GetRequiredService<AppSettings>().Sso.Enabled

                ? sp.GetService<IImpSsoSessionStore>()

                : null,

            sp.GetRequiredService<IUserNotifier>()));

        services.AddSingleton<SessionTurnCoordinator>();

        services.AddSingleton<SessionCompactionService>();

        services.AddSingleton<SubAgentCompletionContinuationService>();

        services.AddSingleton<ISubAgentCompletionNotifier>(sp =>
            sp.GetRequiredService<SubAgentCompletionContinuationService>());

        services.AddSingleton<BackgroundCommandContinuationService>();

        services.AddSingleton<IBackgroundCommandCompletionNotifier>(sp =>
            sp.GetRequiredService<BackgroundCommandContinuationService>());

        services.AddSingleton<IPlanContinuationTracker, PlanContinuationTracker>();

        services.AddSingleton<PlanExecutionContinuationService>();

        services.AddSingleton<ISessionPlanArtifactsClearer>(sp =>
            new SessionPlanArtifactsClearer(
                sp.GetRequiredService<IPlanPhaseAccessor>(),
                sp.GetRequiredService<IPlanRunStore>(),
                sp.GetRequiredService<IPlanArtifactStore>(),
                sp.GetRequiredService<ISessionTaskListStore>(),
                sp.GetRequiredService<ITaskListChangedNotifier>(),
                sp.GetRequiredService<IPlanContinuationTracker>(),
                sp.GetRequiredService<PlanActionBarViewModel>(),
                sp.GetRequiredService<IAppLogger>()));

        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton(sp => new FileEditorViewModel(
            sp.GetRequiredService<WorkspaceFileEditorService>(),
            sp.GetRequiredService<WorkspaceGuard>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<IUserNotifier>()));

        services.AddSingleton(sp => new ContextSidebarViewModel(

            sp.GetRequiredService<IAppPathProvider>(),

            sp.GetRequiredService<IAgentSkillCatalog>(),

            sp.GetRequiredService<IMcpRegistry>(),

            sp.GetRequiredService<AppSettings>(),

            sp.GetRequiredService<ISshWorkspaceClient>()));

        services.AddSingleton<Athlon.Agent.App.Services.Terminal.TerminalSessionRegistry>();
        services.AddSingleton(sp => new Athlon.Agent.App.Services.Workspace.SessionWorkspacePaneCache(
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<Athlon.Agent.App.Services.Terminal.TerminalSessionRegistry>()));
        services.AddSingleton(sp => new WorkspacePaneViewModel(
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<IActiveWorkspaceContext>(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<Athlon.Agent.Infrastructure.Ssh.SshWorkspaceConnectionService>(),
            sp.GetRequiredService<Athlon.Agent.App.Services.Workspace.SessionWorkspacePaneCache>(),
            sp.GetRequiredService<Athlon.Agent.App.Services.Terminal.TerminalSessionRegistry>(),
            sp.GetService<Athlon.Agent.App.Services.SessionRuntimeStore>()));
        services.AddSingleton<Athlon.Agent.App.Services.Workspace.IWorkspacePaneResolver>(sp =>
            sp.GetRequiredService<WorkspacePaneViewModel>());

        services.AddSingleton<Athlon.Agent.App.Services.Browser.BrowserWebViewRegistry>();
        services.AddSingleton<Athlon.Agent.App.Services.Browser.BrowserDevToolsRegistry>();
        services.AddSingleton<Athlon.Agent.App.Services.Browser.BrowserRecordingRegistry>();
        services.AddSingleton<Athlon.Agent.Core.Browser.IBrowserWorkspaceState>(sp =>
            new Athlon.Agent.App.Services.Browser.BrowserWorkspaceState(
                sp.GetRequiredService<Athlon.Agent.App.Services.Workspace.IWorkspacePaneResolver>(),
                sp.GetRequiredService<IAgentRunContextAccessor>()));
        services.AddSingleton<Athlon.Agent.Core.Browser.IBrowserAutomationHost>(sp =>
            new Athlon.Agent.App.Services.Browser.BrowserAutomationHost(
                sp.GetRequiredService<WorkspacePaneViewModel>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.Browser.BrowserWebViewRegistry>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.Browser.BrowserDevToolsRegistry>(),
                sp.GetRequiredService<IAgentRunContextAccessor>(),
                sp.GetRequiredService<IImageAttachmentStore>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.IImageAttachmentPruner>(),
                sp.GetRequiredService<Athlon.Agent.Infrastructure.Browser.BrowserRecordingFileStore>()));
        services.AddSingleton<Athlon.Agent.Core.Terminal.ITerminalWorkspaceState>(sp =>
            new Athlon.Agent.App.Services.Terminal.TerminalWorkspaceState(
                sp.GetRequiredService<Athlon.Agent.App.Services.Workspace.IWorkspacePaneResolver>(),
                sp.GetRequiredService<IAgentRunContextAccessor>()));
        services.AddSingleton<Athlon.Agent.Core.Terminal.ITerminalAutomationHost>(sp =>
            new Athlon.Agent.App.Services.Terminal.TerminalAutomationHost(
                sp.GetRequiredService<WorkspacePaneViewModel>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.Terminal.TerminalSessionRegistry>(),
                sp.GetRequiredService<IAgentRunContextAccessor>()));
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseCaptureGate>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseMonitorFeed>();
        // Real-time mirror for the floating monitor. The store is the seam between the capture path
        // (which publishes what the agent is looking at) and the mirror thread (which follows it);
        // the feed carries raw frames so the monitor never waits on an encode/decode round trip.
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.ComputerUseMirrorTargetStore>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseMirrorFeed>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseMirror>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.IComputerUseDesktopCaptureSession,
            Athlon.Agent.App.Services.ComputerUse.ComputerUseDesktopCaptureSession>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseCaptureService>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseUiAutomationService>();
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.ComputerUseInputService>();
        // Computer Use runs its UI Automation and input in the helper process by default, so a hung
        // target application cannot freeze the host UI thread. The in-process implementations stay
        // registered as the fallback used when the helper executable was not deployed.
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.IComputerUseUiBackend>(sp =>
            Athlon.Agent.App.ServiceCollectionExtensions.HasComputerUseHelper(sp)
                ? new Athlon.Agent.Infrastructure.ComputerUse.HelperComputerUseUiBackend(
                    sp.GetRequiredService<Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient>(),
                    TimeSpan.FromMilliseconds(Math.Max(
                        1000,
                        sp.GetRequiredService<AppSettings>().ComputerUse.UiaCallTimeoutMs)))
                : sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.ComputerUseUiAutomationService>());
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.IComputerUseInputBackend>(sp =>
            Athlon.Agent.App.ServiceCollectionExtensions.HasComputerUseHelper(sp)
                ? new Athlon.Agent.Infrastructure.ComputerUse.HelperComputerUseInputBackend(
                    sp.GetRequiredService<Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient>(),
                    sp.GetRequiredService<AppSettings>().ComputerUse)
                : sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.ComputerUseInputService>());
        // Window-scoped capture runs in the helper: rendering the target window there keeps the
        // preview on the application being operated and never raises it to take a picture.
        // Optional: when the helper exe is missing the factory returns null. Use GetService below —
        // GetRequiredService treats a null instance as "not registered" and aborts startup.
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.IComputerUseWindowCapture>(sp =>
            Athlon.Agent.App.ServiceCollectionExtensions.HasComputerUseHelper(sp)
                ? new Athlon.Agent.Infrastructure.ComputerUse.HelperComputerUseWindowCapture(
                    sp.GetRequiredService<Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient>(),
                    TimeSpan.FromMilliseconds(Math.Max(
                        1000,
                        sp.GetRequiredService<AppSettings>().ComputerUse.UiaCallTimeoutMs)))
                : null!);
        services.AddSingleton<Athlon.Agent.App.Services.ComputerUse.IImageAttachmentPruner,
            Athlon.Agent.App.Services.ComputerUse.ComputerUseAttachmentPruner>();
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.ICuaActivityHighlighter,
            Athlon.Agent.App.Services.ComputerUse.ComputerUseActivityHighlighter>();
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.ComputerUsePointerGate>();
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.ICuaHelperObserver>(sp =>
            new Athlon.Agent.App.Services.ComputerUse.CuaHelperUiObserver(
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ICuaActivityHighlighter>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ComputerUsePointerGate>(),
                sp.GetRequiredService<AppSettings>()));
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.IComputerUseAutomationHost>(sp =>
            new Athlon.Agent.App.Services.ComputerUse.ComputerUseAutomationHost(
                sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.ComputerUseCaptureService>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.IComputerUseUiBackend>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.IComputerUseInputBackend>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.ComputerUseCaptureGate>(),
                sp.GetRequiredService<IImageAttachmentStore>(),
                sp.GetRequiredService<IAgentRunContextAccessor>(),
                sp.GetRequiredService<AuditLogService>(),
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<Athlon.Agent.App.Services.ComputerUse.IImageAttachmentPruner>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ICuaActivityHighlighter>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ComputerUsePointerGate>(),
                sp.GetService<Athlon.Agent.Core.ComputerUse.IComputerUseWindowCapture>(),
                sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ComputerUseMirrorTargetStore>()));

        services.AddSingleton(sp => new KnowledgeViewModel(
            sp.GetRequiredService<IKnowledgeStore>(),
            sp.GetRequiredService<IKnowledgeIndexer>(),
            sp.GetRequiredService<IKnowledgeSearchService>(),
            sp.GetRequiredService<IFileStorageService>(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<IUserNotifier>()));

        services.AddSingleton(sp => new ComposerKnowledgeViewModel(

            sp.GetRequiredService<ISessionKnowledgeState>(),

            sp.GetRequiredService<IKnowledgeStore>(),

            sp.GetRequiredService<AppSettings>(),

            sp.GetRequiredService<ILocalizationService>()));

        services.AddSingleton(sp => new ComposerHarnessViewModel(
            sp.GetRequiredService<ISessionHarnessState>(),
            sp.GetRequiredService<ISessionTaskListStore>(),
            sp.GetRequiredService<ITaskPlanCompletionNotifier>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<ISessionPlanArtifactsClearer>(),
            sp.GetRequiredService<IAppLogger>(),
            teamStore: sp.GetRequiredService<ITeamDefinitionStore>(),
            settingsRepository: sp.GetRequiredService<IAppSettingsRepository>()));

        services.AddSingleton<DebugActionBarViewModel>();
        services.AddSingleton<PlanActionBarViewModel>();
        services.AddSingleton<QuestionBarViewModel>();

        services.AddSingleton<ChatPageViewModel>();


        services.AddSingleton<TeamRunController>();

        services.AddSingleton<TeamsPageViewModel>();

        services.AddSingleton<SkillHubViewModel>();

        services.AddSingleton<AthlonWebStaticServer>();
        services.AddSingleton<RoomDesktopLauncher>();

        services.AddSingleton<MainShellViewModel>();

        services.AddSingleton<ISessionHost>(sp => sp.GetRequiredService<MainShellViewModel>());

        services.AddSingleton<Lazy<ISessionHost>>(sp =>
            new Lazy<ISessionHost>(() => sp.GetRequiredService<ISessionHost>()));

        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<MainShellViewModel>());

        services.AddSingleton<WebView2EnvironmentProvider>();

        services.AddSingleton<MainWindow>();

        return services;

    }

}



