using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Narrow hosts for WebView bridge handlers. Prefer these over the concrete
/// <c>MainShellViewModel</c> type so topic handlers depend on an explicit surface.
/// Implemented by MainShellViewModel; later slices can move bodies onto coordinators.
/// </summary>
public interface IComposerBridgeHost : INotifyPropertyChanged
{
    string? DisplayedSessionId { get; }
    string? CurrentSessionTitle { get; }
    bool IsNavigationSidebarVisible { get; }
    bool IsContextSidebarVisible { get; }
    bool IsWorkspaceMaximized { get; }
    bool HasChatMessages { get; }
    bool IsLoadingSession { get; }
    bool IsBusy { get; }
    bool IsCompacting { get; }
    bool IsComposerStopVisible { get; }
    string? ThemeToggleToolTip { get; }
    string? ContextSidebarToggleToolTip { get; }
    string? NavigationSidebarToggleToolTip { get; }
    string? SessionUsageLine { get; }
    string? LogsPath { get; }
    string ChatWelcomeTitle { get; }
    string ChatWelcomeDescription { get; }
    string? RunOnDisplayName { get; }
    string? ToolAccessDisplayName { get; }

    ChatPageViewModel ChatPage { get; }
    ComposerHarnessViewModel ComposerHarness { get; }
    ComposerKnowledgeViewModel ComposerKnowledge { get; }
    ContextOccupancyViewModel ContextOccupancy { get; }
    DebugActionBarViewModel DebugBar { get; }
    PlanActionBarViewModel PlanBar { get; }
    QuestionBarViewModel QuestionBar { get; }
    ShellErrorBannerViewModel ErrorBanner { get; }
    ShellStatusFeedback StatusFeedback { get; }
    SettingsViewModel Settings { get; }
    ContextSidebarViewModel Sidebar { get; }
    ObservableCollection<QueuedTurnViewModel> QueuedTurns { get; }

    IAsyncRelayCommand ClearContextCommand { get; }

    Task AddPendingFromFilePathsAsync(IEnumerable<string> filePaths);
    ContextMenu BuildRunOnMenu();
    ContextMenu BuildToolAccessMenu();
}

public interface ISidebarBridgeHost : INotifyPropertyChanged
{
    bool IsNavigationSidebarVisible { get; }
    bool IsToolsNavExpanded { get; }
    bool HasAgentRecords { get; }
    bool IsSsoUserVisible { get; }
    string? NavigationSidebarToggleToolTip { get; }
    string SidebarAccountTitle { get; }
    string SidebarAccountSubtitle { get; }
    string? SsoAvatarInitial { get; }

    ChatPageViewModel ChatPage { get; }
    ComposerHarnessViewModel ComposerHarness { get; }
    AppUpdateBannerViewModel UpdateBanner { get; }
    ObservableCollection<AgentRecordGroupViewModel> AgentRecordGroups { get; }
    ObservableCollection<QueuedTurnViewModel> QueuedTurns { get; }

    IAsyncRelayCommand NewSessionCommand { get; }
    IAsyncRelayCommand<AgentRecordGroupViewModel?> NewSessionInWorkspaceCommand { get; }
    IRelayCommand<string> NavigateCommand { get; }
    IAsyncRelayCommand<SessionHistoryItemViewModel?> LoadSessionCommand { get; }
    IAsyncRelayCommand<SessionHistoryItemViewModel?> RenameSessionCommand { get; }
    IAsyncRelayCommand<SessionHistoryItemViewModel?> DeleteSessionCommand { get; }
    IAsyncRelayCommand ToggleNavigationSidebarCommand { get; }
    IAsyncRelayCommand ToggleToolsNavExpandedCommand { get; }
    IAsyncRelayCommand OpenAthlonWebCommand { get; }
    IAsyncRelayCommand OpenChatRoomCommand { get; }
    IRelayCommand SsoLogoutCommand { get; }
}

public interface IShellLayoutBridgeHost : INotifyPropertyChanged
{
    AppPage CurrentPage { get; set; }
    bool IsNavigationSidebarVisible { get; }
    bool IsContextSidebarVisible { get; }
    bool IsWorkspaceMaximized { get; }
    double NavigationSidebarWidth { get; }
    double ContextSidebarWidth { get; }
    string? ThemeToggleToolTip { get; }
    string? ContextSidebarToggleToolTip { get; }
    string? NavigationSidebarToggleToolTip { get; }

    ShellErrorBannerViewModel ErrorBanner { get; }

    IAsyncRelayCommand ToggleThemeCommand { get; }
    IAsyncRelayCommand ToggleContextSidebarCommand { get; }
    IAsyncRelayCommand ToggleNavigationSidebarCommand { get; }

    void UpdateNavigationSidebarWidth(double width);
    void UpdateContextSidebarWidth(double width);
    Task PersistUiLayoutForSidebarAsync();
}

public interface ISettingsBridgeHost
{
    AppPage CurrentPage { get; set; }
    SettingsViewModel Settings { get; }
    AppUpdateBannerViewModel UpdateBanner { get; }
}

public interface IWorkspaceBridgeHost : INotifyPropertyChanged
{
    bool HasSessionWorkspace { get; }
    bool IsWorkspaceMaximized { get; }
    bool CanAcceptRemoteFileDrop { get; }
    /// <summary>Computer use is armed: the workspace entry shows it and turns green.</summary>
    bool IsComputerUseActive { get; }

    WorkspacePaneViewModel WorkspacePane { get; }
    ContextSidebarViewModel Sidebar { get; }

    IAsyncRelayCommand ConfigureWorkspaceCommand { get; }
    IRelayCommand OpenChangesWorkspaceTabCommand { get; }
    IRelayCommand ToggleWorkspaceMaximizedCommand { get; }
    IRelayCommand ToggleComputerUseCommand { get; }
    IAsyncRelayCommand<WorkspaceTreeNodeViewModel?> OpenWorkspaceTreeNodeInEditorCommand { get; }
    IRelayCommand<WorkspaceTreeNodeViewModel?> OpenWorkspaceTreeNodeInExplorerCommand { get; }
    IAsyncRelayCommand<WorkspaceTreeNodeViewModel?> DownloadWorkspaceTreeNodeCommand { get; }
    IRelayCommand<WorkspaceTreeNodeViewModel?> DeleteWorkspaceItemCommand { get; }

    Task UploadLocalPathsToRemoteAsync(
        IReadOnlyList<string> localPaths,
        string? hitNodeFullPath,
        bool hitNodeIsDirectory);
}

public interface IEditorBridgeHost
{
    FileEditorViewModel FileEditor { get; }
}

public interface IKnowledgeBridgeHost
{
    AppPage CurrentPage { get; set; }
    KnowledgeViewModel KnowledgePageVm { get; }
}

public interface ITeamsBridgeHost
{
    AppPage CurrentPage { get; set; }
    TeamsPageViewModel TeamsPageVm { get; }
    IRelayCommand NavigateBackCommand { get; }
}

public interface ISkillHubBridgeHost
{
    AppPage CurrentPage { get; set; }
    SkillHubViewModel SkillHubVm { get; }
}
