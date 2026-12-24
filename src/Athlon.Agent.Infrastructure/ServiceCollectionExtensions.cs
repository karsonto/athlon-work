using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Infrastructure.Storage.Repositories;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Infrastructure.Harness;
using Athlon.Agent.Infrastructure.History;
using Athlon.Agent.Infrastructure.Memory;
using Athlon.Agent.Core.Memory;
using Athlon.Agent.Core.Prompt;
using Athlon.Agent.Core.Licensing;
using Athlon.Agent.Core.Middleware;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Audio;
using Athlon.Agent.Infrastructure.Audio;
using Athlon.Agent.Infrastructure.BehaviorReport;
using Athlon.Agent.Infrastructure.Knowledge;
using Athlon.Agent.Infrastructure.Licensing;
using Athlon.Agent.Infrastructure.Prompt;
using Athlon.Agent.Infrastructure.Sso;
using Athlon.Agent.Core.Storage;
using Athlon.Agent.Infrastructure.Cli;
using Athlon.Agent.Infrastructure.Storage;
using Athlon.Agent.Infrastructure.Storage.Repositories;
using Athlon.Agent.Infrastructure.Ssh;
using Athlon.Agent.Infrastructure.SubAgents;
using Athlon.Agent.Core.Cli;
using Athlon.Agent.Core.Debug;
using Athlon.Agent.Core.Plan;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Athlon.Agent.Core.RuntimeDiagnostics;
using Athlon.Agent.Infrastructure.RuntimeDiagnostics;
using Athlon.Agent.Infrastructure.Room;

namespace Athlon.Agent.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the infrastructure graph.
    /// </summary>
    /// <param name="productName">
    /// Display name reported to the behavior-report service (the management dashboard groups by it).
    /// </param>
    /// <param name="productVersion">
    /// Primary version reported upstream. Callers should pass the <c>AssemblyInformationalVersion</c>
    /// (the Velopack release version, e.g. <c>3.3.1</c>); omitting it previously left every report
    /// stamped with the literal "dev", which made per-version dashboards meaningless.
    /// </param>
    /// <param name="productFileVersion">
    /// Secondary version (<c>AssemblyVersion</c> / <c>FileVersion</c>, e.g. <c>3.0.1.0</c>). It is sent
    /// alongside the primary one because the two disagree today: the csproj pins 3.0.1 while Release
    /// publishes with <c>-p:Version=&lt;tag&gt;</c>. Reporting both lets the dashboard tell which
    /// version semantic it is looking at instead of guessing.
    /// </param>
    [SupportedOSPlatform("windows")]
    public static IServiceCollection AddAthlonInfrastructure(
        this IServiceCollection services,
        string? productName = null,
        string? productVersion = null,
        string? productFileVersion = null)
    {
        var resolvedProductName = string.IsNullOrWhiteSpace(productName)
            ? "Lingshu Agent"
            : productName.Trim();
        var resolvedProductVersion = string.IsNullOrWhiteSpace(productVersion)
            ? ResolveFallbackVersion(informational: true)
            : productVersion.Trim();
        var resolvedFileVersion = string.IsNullOrWhiteSpace(productFileVersion)
            ? ResolveFallbackVersion(informational: false)
            : productFileVersion.Trim();

        var paths = new AppPathProvider();
        paths.EnsureCreated();
        var jsonFileStore = new JsonFileStore();
        var settingsPath = Path.Combine(paths.ConfigPath, "settings.json");
        var settings = LoadSettings(settingsPath) ?? new AppSettings();
        var logger = AppLogger.Create(settings.Logging, paths.LogsPath);

        services.AddSingleton(settings);
        services.AddSingleton<IAppPathProvider>(paths);
        services.AddSingleton<IAdAccountResolver, FallbackAdAccountResolver>();
        services.AddSingleton<ILicenseValidator, LicenseValidator>();
        services.AddSingleton<ILicenseStore, LicenseStore>();
        services.AddSingleton<IAgentHostEnvironment, AgentHostEnvironment>();
        services.AddAthlonSkills();
        services.AddAthlonEnvironmentPrompt();
        services.AddSingleton<IJsonFileStore>(jsonFileStore);
        services.AddSingleton<ICredentialStore, DpapiCredentialStore>();
        services.AddSingleton<AthlonWebChatForwarder>();
        services.AddSingleton<AthlonWebTrainingIngest>();
        services.AddSingleton<IImpSsoSessionStore, ImpSsoSessionStore>();
        services.AddSingleton<ICurrentSsoUserContext, CurrentSsoUserContext>();
        services.AddHttpClient<IImpSsoAuthService, ImpSsoAuthService>(
            static client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<IAppLogger>(logger);
        services.AddHttpClient("BehaviorReport", static client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient("SkillHub", static client => client.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<Athlon.Agent.Infrastructure.SkillHub.ISkillHubClient,
            Athlon.Agent.Infrastructure.SkillHub.SkillHubClient>();
        services.AddSingleton<Athlon.Agent.Infrastructure.SkillHub.SkillPackageInstaller>();
        services.AddSingleton<IEventManager>(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = httpFactory.CreateClient("BehaviorReport");
            var sessionStore = sp.GetService<IImpSsoSessionStore>();
            BehaviorEventManager.Instance.Configure(
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<IAppPathProvider>(),
                httpClient,
                sp.GetRequiredService<IAppLogger>(),
                sessionStore,
                productName: resolvedProductName,
                productVersion: resolvedProductVersion,
                productFileVersion: resolvedFileVersion,
                credentialStore: sp.GetService<ICredentialStore>());
            return BehaviorEventManager.Instance;
        });
        RegisterSessionStorageAndRepositories(services);
        services.AddSingleton<CliSessionMap>();
        services.AddSingleton<CliIpcServer>();
        services.AddHttpClient<IAgentModelClient, OpenAiCompatibleChatModelClient>(
                static client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(static () => ModelHttpClientHandler.Create());
        services.AddSingleton<IAgentOrchestrator, AgentOrchestrator>();
        services.AddSingleton<IDebugPhaseAccessor, DebugPhaseAccessor>();
        services.AddSingleton<IDebugSessionState, DebugSessionState>();
        services.AddSingleton<IDebugRunStore, Athlon.Agent.Infrastructure.Debug.FileDebugRunStore>();
        services.AddSingleton<IDebugTurnOrchestrator, DebugTurnOrchestrator>();
        services.AddSingleton<IPlanPhaseAccessor, PlanPhaseAccessor>();
        services.AddSingleton<IPlanSessionState, PlanSessionState>();
        services.AddSingleton<IPlanRunStore, Athlon.Agent.Infrastructure.Plan.InMemoryPlanRunStore>();
        services.AddSingleton<IPlanArtifactStore, Athlon.Agent.Infrastructure.Plan.FilePlanArtifactStore>();
        services.AddSingleton<IPlanTurnOrchestrator, PlanTurnOrchestrator>();
        services.AddSingleton<IUserQuestionState, UserQuestionState>();
        services.AddSingleton<AgentTurnForceCompactBridge>(sp =>
            new AgentTurnForceCompactBridge(() => sp.GetRequiredService<IAgentRuntime>()));
        services.AddSingleton<IAgentTurnForceCompact>(sp => sp.GetRequiredService<AgentTurnForceCompactBridge>());
        services.AddSingleton<ToolInvocationPipeline>(sp =>
        {
            var storage = sp.GetRequiredService<IFileStorageService>();
            var toolResultEvictor = sp.GetRequiredService<IToolResultEvictor>();
            var toolRouter = sp.GetRequiredService<IToolRouter>();
            var runContextAccessor = sp.GetRequiredService<IAgentRunContextAccessor>();
            var settings = sp.GetRequiredService<AppSettings>();
            var logger = sp.GetRequiredService<IAppLogger>();
            return new ToolInvocationPipeline(
                storage,
                toolResultEvictor,
                () => runContextAccessor.Current?.ToolRouter ?? toolRouter,
                runContextAccessor,
                () => settings.ToolPermissions.ApprovalEnabled,
                logger,
                sp.GetService<IEventManager>(),
                sp.GetRequiredService<IRuntimeDiagnosticEventSink>(),
                sp.GetService<Athlon.Agent.Core.IToolApprovalGate>());
        });
        services.AddSingleton<AgentTurnCoordinator>();
        services.AddSingleton<AgentRuntime>(sp =>
        {
            var bridge = sp.GetRequiredService<AgentTurnForceCompactBridge>();
            var runtime = ActivatorUtilities.CreateInstance<AgentRuntime>(sp);
            bridge.Attach(runtime);
            return runtime;
        });
        services.AddSingleton<IAgentRuntime>(sp => sp.GetRequiredService<AgentRuntime>());
        RegisterToolsAndWorkspaces(services);
        services.AddSingleton<SubAgentSystemPromptOrchestrator>();
        services.AddSingleton<ISubAgentSessionStore, FileSubAgentSessionStore>();
        services.AddSingleton<ISubAgentRegistry, FileSubAgentRegistry>();
        services.AddSingleton<ISubAgentTaskStore, FileSubAgentTaskStore>();
        services.AddSingleton<ISubAgentCompletionStore, FileSubAgentCompletionStore>();
        services.AddSingleton<ISubAgentRunControl, SubAgentRunControl>();
        services.AddSingleton<ISubAgentCardSink, NullSubAgentCardSink>();
        services.AddSingleton<SubAgentCardRegistry>();
        services.AddSingleton<SubAgentRunExecutor>();
        services.AddSingleton<SubAgentBackgroundExecutor>();
        services.AddSingleton<ISubAgentSessionManager, SubAgentSessionManager>();
        services.AddSingleton<Lazy<ISubAgentSessionManager>>(static sp =>
            new Lazy<ISubAgentSessionManager>(() => sp.GetRequiredService<ISubAgentSessionManager>()));
        if (settings.SubAgent.Enabled)
        {
            services.AddSingleton<IAgentTool, SubAgentTool>();
            services.AddSingleton<IRuntimeContextContributor, SubAgentCompletionPromptContributor>();
        }

        RegisterTeams(services);

        RegisterCompactionMemoryAndMiddleware(services);
        RegisterRoom(services);
        return services;
    }

    private static void RegisterRoom(IServiceCollection services)
    {
        // Room types take ILogger<T>; MS.DI does not provide these without AddLogging().
        services.AddLogging();
        services.AddSingleton<RoomStore>();
        services.AddSingleton<RoomDockerSandbox>();
        services.AddSingleton<IRoomDockerSandbox>(sp => sp.GetRequiredService<RoomDockerSandbox>());
        services.AddSingleton<RoomCloudSandbox>();
        services.AddSingleton<IRoomSandboxBackendResolver, RoomSandboxBackendResolver>();
        services.AddSingleton<RoomSshAttachmentService>();
        services.AddSingleton<AthlonRoomServer>();
        services.AddSingleton<RoomAgentProfileStore>();
        services.AddSingleton<RoomAgentSessionStore>();
        services.AddSingleton<RoomParticipationStore>();
        services.AddSingleton<RoomParticipationRouter>();
        services.AddSingleton<RoomMemoryStore>();
        services.AddSingleton<RoomIdleSummarizeScheduler>();
        services.AddSingleton<RoomAgentBridge>();
        services.AddSingleton<IAgentTool, RoomShareFileTool>();
    }

    private static void RegisterSessionStorageAndRepositories(IServiceCollection services)
    {
        services.AddSingleton<SessionDirectoryService>();
        services.AddSingleton<SessionIndexCoordinator>();
        services.AddSingleton<ISessionStorageRepository, SessionStorageFileRepository>();
        services.AddSingleton<IConversationDisplayRepository, ConversationDisplayFileRepository>();
        services.AddSingleton<ISessionArtifactRepository, SessionArtifactFileRepository>();
        services.AddSingleton<CompactionSurfaceFileStore>();
        services.AddSingleton<ICompactionSurfaceStore>(sp => sp.GetRequiredService<CompactionSurfaceFileStore>());
        services.AddSingleton<SessionEventFileStore>();
        services.AddSingleton<ISessionEventStore>(sp =>
            sp.GetRequiredService<SessionEventFileStore>());
        services.AddSingleton<SessionSurfaceAccess>();
        services.AddSingleton<IAppSettingsRepository, AppSettingsFileRepository>();
        services.AddSingleton<IAttemptEventRecorder>(sp =>
            new Storage.Repositories.AttemptEventRecorder(
                sp.GetRequiredService<IAppPathProvider>(),
                sp.GetRequiredService<AppSettings>()));
        services.AddSingleton<IFileStorageService, FileStorageService>();
        services.AddSingleton<ImmediateConversationTranscriptWriter>();
        services.AddSingleton<IConversationTranscriptWriter>(sp =>
            sp.GetRequiredService<ImmediateConversationTranscriptWriter>());
        services.AddSingleton<IDesktopSessionRunProbe>(_ => NullDesktopSessionRunProbe.Instance);
    }

    private static void RegisterToolsAndWorkspaces(IServiceCollection services)
    {
        services.AddSingleton<IImageAttachmentReader, ImageAttachmentReader>();
        services.AddSingleton<IImageAttachmentStore, ImageAttachmentStore>();
        services.AddSingleton<IChatDocumentAttachmentExtractor, ChatDocumentAttachmentExtractor>();
        services.AddSingleton<IMcpRegistry, McpRegistry>();
        services.AddSingleton<Athlon.Agent.Core.Tools.IToolAvailabilityContextFactory, Athlon.Agent.Infrastructure.Tools.ToolAvailabilityContextFactory>();
        services.AddSingleton<Athlon.Agent.Infrastructure.Tools.McpAdvertisementPolicy>();
        services.AddSingleton<IToolRouter, CompositeToolRouter>();
        services.AddSingleton<IAgentRunContextAccessor, AgentRunContextAccessor>();
        services.AddSingleton<IActiveWorkspaceContext, ActiveWorkspaceContext>();
        services.AddSingleton<IActiveAgentSessionContext, ActiveAgentSessionContext>();
        services.AddSingleton<ISessionHttpLogService, SessionHttpLogService>();
        services.AddSingleton<Athlon.Agent.Core.Browser.IBrowserWorkspaceState>(
            Athlon.Agent.Core.Browser.NullBrowserWorkspaceState.Instance);
        services.AddSingleton<Athlon.Agent.Core.Browser.IBrowserAutomationHost>(
            Athlon.Agent.Core.Browser.NullBrowserAutomationHost.Instance);
        services.AddSingleton<Athlon.Agent.Core.Terminal.ITerminalWorkspaceState>(
            Athlon.Agent.Core.Terminal.NullTerminalWorkspaceState.Instance);
        services.AddSingleton<Athlon.Agent.Core.Terminal.ITerminalAutomationHost>(
            Athlon.Agent.Core.Terminal.NullTerminalAutomationHost.Instance);
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.IComputerUseAutomationHost>(
            Athlon.Agent.Core.ComputerUse.NullComputerUseAutomationHost.Instance);
        services.AddSingleton<WorkspaceGuard>();
        services.AddSingleton<SshWorkspaceClient>();
        services.AddSingleton<ISshWorkspaceClient>(sp => sp.GetRequiredService<SshWorkspaceClient>());
        services.AddSingleton<ISshConnectionRegistry>(sp => sp.GetRequiredService<SshWorkspaceClient>());
        services.AddSingleton<SshWorkspaceConnectionService>();
        services.AddSingleton<WorkspaceFileEditorService>();
        services.AddSingleton<IKnowledgePageOcr, VisionChatKnowledgeOcr>();
        services.AddSingleton<IKnowledgeGraphExtractor, ChatKnowledgeGraphExtractor>();
        services.AddSingleton<KnowledgeDocumentExtractor>();
        services.AddSingleton<KnowledgeChunker>();
        services.AddSingleton<IKnowledgeStore, SqliteKnowledgeStore>();
        services.AddSingleton<IKnowledgeIndexer, KnowledgeIndexerService>();
        services.AddSingleton<IKnowledgeSearchService, KnowledgeSearchService>();
        services.AddSingleton<ISessionKnowledgeState, SessionKnowledgeState>();
        services.AddSingleton<ISessionHarnessState, SessionHarnessState>();
        services.AddSingleton<ISessionTaskListStore, FileSessionTaskListStore>();
        services.AddSingleton<ITaskListChangedNotifier, TaskListChangedNotifier>();
        services.AddHttpClient<IEmbeddingClient, OpenAiCompatibleEmbeddingClient>(
                static client => client.Timeout = TimeSpan.FromMinutes(5))
            .ConfigurePrimaryHttpMessageHandler(static () => ModelHttpClientHandler.Create());
        // TTS synthesis streams audio, so the timeout must be infinite: the deadline applies to the
        // whole response body, and a long utterance can legitimately take minutes to synthesize.
        services.AddHttpClient<ITtsClient, OpenAiCompatibleTtsClient>(
                static client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(static () => ModelHttpClientHandler.Create());
        services.AddSingleton<AuditLogService>();
        services.AddSingleton<RuntimeDiagnosticEventSink>();
        services.AddSingleton<IRuntimeDiagnosticEventSink>(sp => sp.GetRequiredService<RuntimeDiagnosticEventSink>());
        services.AddSingleton<ExecuteCommandProcessRegistry>();
        services.AddSingleton<BackgroundCommandRegistry>();
        services.AddSingleton<IAgentTool, FileListTool>();
        services.AddSingleton<IAgentTool, FileReadTool>();
        services.AddSingleton<IAgentTool, FileWriteTool>();
        services.AddSingleton<IAgentTool, FileEditTool>();
        services.AddSingleton<IAgentTool, ApplyPatchTool>();
        services.AddSingleton<IAgentTool, GrepFilesTool>();
        services.AddSingleton<IAgentTool, GlobFilesTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.RuntimeDiagnostics.DiagnoseLogsTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Plan.PublishPlanTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Plan.AskUserTool>();
        services.AddSingleton<IAgentTool, ExecuteCommandTool>();
        services.AddSingleton<IAgentTool, SshFileListTool>();
        services.AddSingleton<IAgentTool, SshFileReadTool>();
        services.AddSingleton<IAgentTool, SshFileWriteTool>();
        services.AddSingleton<IAgentTool, SshFileEditTool>();
        services.AddSingleton<IAgentTool, SshApplyPatchTool>();
        services.AddSingleton<IAgentTool, SshGrepFilesTool>();
        services.AddSingleton<IAgentTool, SshGlobFilesTool>();
        services.AddSingleton<IAgentTool, SshExecuteCommandTool>();
        services.AddSingleton<IAgentTool, KnowledgeSearchTool>();
        services.AddSingleton<IAgentTool, LoadSkillThroughPathTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserTabsTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserNavigateTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserScreenshotTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserGetPageInfoTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserAriaQueryTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserAriaInteractTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserWaitForAriaTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserDevToolsTool>();
        services.AddSingleton<Athlon.Agent.Infrastructure.Browser.BrowserRecordingFileStore>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Browser.BrowserRecordingTool>();
        services.AddSingleton<IRuntimeContextContributor, Athlon.Agent.Infrastructure.Browser.BrowserToolsPromptContributor>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Terminal.TerminalOpenTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Terminal.TerminalSendInputTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Terminal.TerminalReadTool>();
        services.AddSingleton<IRuntimeContextContributor, Athlon.Agent.Infrastructure.Terminal.TerminalToolsPromptContributor>();
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.CuaHandleStore>();
        services.AddSingleton<Athlon.Agent.Core.ComputerUse.ICuaApplicationGrantStore>(
            _ => new Athlon.Agent.Infrastructure.ComputerUse.JsonCuaApplicationGrantStore());
        services.AddSingleton(sp => new Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient(
            sp.GetService<Athlon.Agent.Core.ComputerUse.ICuaHelperObserver>()));
        services.AddSingleton<Athlon.Agent.Core.IToolApprovalGate,
            Athlon.Agent.Infrastructure.ComputerUse.CuaApplicationApprovalGate>();
        services.AddSingleton<IAgentTool>(sp => new Athlon.Agent.Infrastructure.ComputerUse.CuaTool(
            sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.IComputerUseAutomationHost>(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.CuaHandleStore>(),
            sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.ICuaApplicationGrantStore>(),
            sp.GetRequiredService<IAgentRunContextAccessor>(),
            sp.GetService<Athlon.Agent.Infrastructure.ComputerUse.CuaHelperClient>()));
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.ComputerUse.CuaApiReferenceTool>();
        services.AddSingleton<IAgentTool>(sp => new Athlon.Agent.Infrastructure.ComputerUse.CuaResetTool(
            sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.IComputerUseAutomationHost>(),
            sp.GetRequiredService<Athlon.Agent.Core.ComputerUse.CuaHandleStore>(),
            sp.GetRequiredService<IAgentRunContextAccessor>()));
        services.AddSingleton<IRuntimeContextContributor, Athlon.Agent.Infrastructure.ComputerUse.ComputerUseToolsPromptContributor>();
        services.AddSingleton<Lazy<ChildAgentToolRouter>>(static sp => new Lazy<ChildAgentToolRouter>(() =>
            new ChildAgentToolRouter(
                sp.GetServices<IAgentTool>(),
                sp.GetRequiredService<IMcpRegistry>(),
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<IActiveAgentSessionContext>(),
                sp.GetRequiredService<ISessionKnowledgeState>(),
                sp.GetRequiredService<ISessionHarnessState>(),
                sp.GetRequiredService<IAgentRunContextAccessor>(),
                sp.GetRequiredService<IDebugPhaseAccessor>(),
                sp.GetRequiredService<IPlanPhaseAccessor>(),
                sp.GetRequiredService<WorkspaceGuard>(),
                sp.GetRequiredService<Athlon.Agent.Core.Browser.IBrowserWorkspaceState>(),
                sp.GetRequiredService<Athlon.Agent.Core.Terminal.ITerminalWorkspaceState>(),
                sp.GetRequiredService<Athlon.Agent.Core.Tools.IToolAvailabilityContextFactory>(),
                sp.GetRequiredService<Athlon.Agent.Infrastructure.Tools.McpAdvertisementPolicy>(),
                sp.GetService<IRuntimeDiagnosticEventSink>(),
                sp.GetService<IAppLogger>())));
    }

    private static void RegisterTeams(IServiceCollection services)
    {
        // Agent Teams — stores always registered; tools only when Teams.Enabled
        services.AddSingleton<IAgentProfileStore, Athlon.Agent.Infrastructure.Teams.FileAgentProfileStore>();
        services.AddSingleton<ITeamDefinitionStore, Athlon.Agent.Infrastructure.Teams.FileTeamDefinitionStore>();
        services.AddSingleton<ITeamTaskStore, Athlon.Agent.Infrastructure.Teams.FileTeamTaskStore>();
        services.AddSingleton<ITeamTraceStore, Athlon.Agent.Infrastructure.Teams.FileTeamTraceStore>();
        services.AddSingleton<ITeamMemoryStore, Athlon.Agent.Infrastructure.Teams.FileTeamMemoryStore>();
        services.AddSingleton<Athlon.Agent.Infrastructure.Teams.TeamMemberSystemPromptOrchestrator>();
        services.AddSingleton<ITeamMemberRunExecutor, Athlon.Agent.Infrastructure.Teams.TeamMemberRunExecutor>();
        services.AddSingleton<ITeamTaskOrchestrator, Athlon.Agent.Infrastructure.Teams.TeamTaskOrchestrator>();
        // Always register; each tool no-ops when Teams.Enabled is false (avoids restart after toggle).
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamProgressTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamMemoryTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamListMembersTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamPlanTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamCreateSubtaskTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamDispatchTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamRedispatchTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamAwaitTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamCollectTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamSubmitResultTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamAskUserTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamCancelSubtaskTool>();
        services.AddSingleton<IAgentTool, Athlon.Agent.Infrastructure.Teams.TeamReportResultTool>();
    }

    private static void RegisterCompactionMemoryAndMiddleware(IServiceCollection services)
    {
        services.AddSingleton<ITokenEstimatorCalibrator, TokenEstimatorCalibrator>();
        services.AddSingleton<ISessionUsageAccumulator, SessionUsageAccumulator>();
        services.AddSingleton<IPromptPressureStore, PromptPressureStore>();
        services.AddSingleton<IContextCompactRequestStore, ContextCompactRequestStore>();
        services.AddSingleton<ISessionToolStormStore, SessionToolStormStore>();
        services.AddSingleton<IConversationCompactor, ConversationCompactor>();
        services.AddSingleton<IToolResultEvictor, ToolResultEvictor>();
        services.AddSingleton<IPreCompletionPipeline, PreCompletionPipeline>();
        // Long-term memory services
        services.AddSingleton<ILongTermMemory, FileLongTermMemory>();
        // Account-level habit profile. Registered through a factory so a future remote backend only
        // changes ProfileMemoryFactory; today every value resolves to the local file implementation.
        services.AddSingleton<IProfileMemory>(ProfileMemoryFactory.Create);
        services.AddSingleton<ProfileRefreshPolicy>();
        services.AddSingleton<MemoryFlushService>();
        services.AddSingleton<MemoryConsolidationService>();
        services.AddSingleton<IPostTurnMemoryProcessor, PostTurnMemoryProcessor>();
        services.AddSingleton<IAgentTool, MemoryTool>();
        services.AddSingleton<IAgentTool, SessionTool>();
        services.AddSingleton<IAgentTool, TodoWriteTool>();
        services.AddSingleton<IRuntimeContextContributor, BackgroundCommandPromptContributor>();
        services.AddSingleton<IRuntimeContextContributor, HostWorkspaceRuntimeContributor>();
        services.AddSingleton<IRuntimeContextContributor, DebugRuntimeContextContributor>();
        services.AddSingleton<IRuntimeContextContributor, PlanRuntimeContextContributor>();
        services.AddSingleton<IRuntimeContextContributor, ApprovedPlanRuntimeContributor>();
        services.AddSingleton<IRuntimeContextContributor, MemoryPromptContributor>();
        services.AddSingleton<IRuntimeContextContributor, TaskListPromptContributor>();
        services.AddSingleton<CompactionTurnMiddleware>();
        services.AddSingleton<IAgentTurnMiddleware, CompactionTurnMiddleware>();
        services.AddSingleton<IAgentTurnMiddleware, PostTurnMemoryMiddleware>();
        services.AddSingleton<IAgentTurnMiddleware, ToolStormTurnMiddleware>();
        services.AddSingleton<AgentTurnMiddlewarePipeline>();
    }

    private static AppSettings? LoadSettings(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            return null;
        }

        var json = File.ReadAllText(settingsPath);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonFileStore.Options);
        if (settings is null)
        {
            return null;
        }

        return settings;
    }

    /// <summary>
    /// Reads this assembly's version when the host did not supply one. The App layer normally passes
    /// the values explicitly (it owns the entry assembly), so this only covers direct Infrastructure
    /// consumers such as tests and the CLI.
    /// </summary>
    private static string ResolveFallbackVersion(bool informational)
    {
        try
        {
            var assembly = typeof(ServiceCollectionExtensions).Assembly;
            if (informational)
            {
                var value = assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                    .InformationalVersion;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    // Strip the "+<commit>" metadata suffix the SDK appends.
                    return value.Split('+')[0];
                }
            }

            return assembly.GetName().Version?.ToString(3) ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }
}
