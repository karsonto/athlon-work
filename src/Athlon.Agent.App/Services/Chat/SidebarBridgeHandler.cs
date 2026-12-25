using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Connects the React Navigation Sidebar WebView to <see cref="MainShellViewModel"/> via
/// <see cref="WebBridgeDispatcher"/> so left navigation, session groups, queued turns, tasks,
/// more-tools navigation, and account/settings actions run on the unified React + IPC stack.
/// </summary>
public sealed class SidebarBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly ISidebarBridgeHost _shell;
    private readonly BridgeStatePusher _pusher;
    private readonly SessionPinStore _pins;
    private bool _disposed;

    public SidebarBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        ISidebarBridgeHost shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _shell = shell;
        _pins = new SessionPinStore(new Athlon.Agent.Infrastructure.AppPathProvider());
        _pusher = new BridgeStatePusher(
            "sidebar",
            postJson,
            isReady,
            BuildStateSnapshot,
            dispatcher);

        RegisterMethods(_bridge);
        SubscribeHostEvents();

        if (isReady())
        {
            SchedulePushState();
        }
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync(WebBridgeMethods.Sidebar.GetState, _ => BuildStateSnapshot());

        // Alias of shell.toggleNavigationSidebar — kept for older page builds.
        bridge.RegisterSync(WebBridgeMethods.Sidebar.ToggleSidebar, _ =>
        {
            if (_shell.ToggleNavigationSidebarCommand.CanExecute(null))
            {
                _shell.ToggleNavigationSidebarCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.NewSession, _ =>
        {
            if (_shell.NewSessionCommand.CanExecute(null))
            {
                _shell.NewSessionCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.NewSessionInWorkspace, parameters =>
        {
            var groupKey = GetString(parameters, "groupKey");
            var group = _shell.AgentRecordGroups.FirstOrDefault(g =>
                string.Equals(g.Key, groupKey, StringComparison.Ordinal));
            if (group is not null && _shell.NewSessionInWorkspaceCommand.CanExecute(group))
            {
                _shell.NewSessionInWorkspaceCommand.Execute(group);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.Navigate, parameters =>
        {
            var target = GetString(parameters, "target");
            if (!string.IsNullOrWhiteSpace(target) && _shell.NavigateCommand.CanExecute(target))
            {
                _shell.NavigateCommand.Execute(target);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.ToggleGroup, parameters =>
        {
            var groupKey = GetString(parameters, "groupKey");
            var group = _shell.AgentRecordGroups.FirstOrDefault(g =>
                string.Equals(g.Key, groupKey, StringComparison.Ordinal));
            if (group is not null && group.ToggleExpandedCommand.CanExecute(null))
            {
                group.ToggleExpandedCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.LoadSession, async parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            var item = FindSessionItem(sessionId);
            if (item is not null && _shell.LoadSessionCommand.CanExecute(item))
            {
                await _shell.LoadSessionCommand.ExecuteAsync(item).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.StopSession, parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            var item = FindSessionItem(sessionId);
            if (item is not null && item.StopSessionCommand.CanExecute(null))
            {
                item.StopSessionCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.DeleteSession, async parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            var item = FindSessionItem(sessionId);
            if (item is not null && _shell.DeleteSessionCommand.CanExecute(item))
            {
                await _shell.DeleteSessionCommand.ExecuteAsync(item).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(sessionId))
                {
                    _pins.Forget(sessionId);
                }
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.RenameSession, async parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            var title = GetString(parameters, "title");
            var item = FindSessionItem(sessionId);
            if (item is null || string.IsNullOrWhiteSpace(title))
            {
                item?.CancelRename();
                SchedulePushState();
                return new { ok = false };
            }

            item.RenameDraft = title;
            if (_shell.RenameSessionCommand.CanExecute(item))
            {
                await _shell.RenameSessionCommand.ExecuteAsync(item).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.TogglePin, parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                _pins.Toggle(sessionId);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.ToggleToolsNav, _ =>
        {
            if (_shell.ToggleToolsNavExpandedCommand.CanExecute(null))
            {
                _shell.ToggleToolsNavExpandedCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.OpenAthlonWeb, async _ =>
        {
            if (_shell.OpenAthlonWebCommand.CanExecute(null))
            {
                await _shell.OpenAthlonWebCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        // Athlon Teams = chat room (Shell_ChatRoom), not the Agent Teams config page.
        bridge.Register(WebBridgeMethods.Sidebar.OpenChatRoom, async _ =>
        {
            if (_shell.OpenChatRoomCommand.CanExecute(null))
            {
                await _shell.OpenChatRoomCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.DeleteTaskPlan, async _ =>
        {
            if (_shell.ComposerHarness.DeleteTaskPlanCommand.CanExecute(null))
            {
                await _shell.ComposerHarness.DeleteTaskPlanCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.SsoLogout, _ =>
        {
            if (_shell.SsoLogoutCommand.CanExecute(null))
            {
                _shell.SsoLogoutCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.OpenUpdateDialog, _ =>
        {
            if (_shell.UpdateBanner.OpenUpdateDialogCommand.CanExecute(null))
            {
                _shell.UpdateBanner.OpenUpdateDialogCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.InstallUpdate, async _ =>
        {
            if (_shell.UpdateBanner.OpenUpdateDialogCommand.CanExecute(null))
            {
                _shell.UpdateBanner.OpenUpdateDialogCommand.Execute(null);
            }
            else if (_shell.UpdateBanner.InstallUpdateCommand.CanExecute(null))
            {
                await _shell.UpdateBanner.InstallUpdateCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.UpdateLater, _ =>
        {
            if (_shell.UpdateBanner.LaterCommand.CanExecute(null))
            {
                _shell.UpdateBanner.LaterCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.UpdateSkip, async _ =>
        {
            if (_shell.UpdateBanner.SkipThisVersionCommand.CanExecute(null))
            {
                await _shell.UpdateBanner.SkipThisVersionCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Sidebar.UpdateRestart, async _ =>
        {
            if (_shell.UpdateBanner.RestartNowCommand.CanExecute(null))
            {
                await _shell.UpdateBanner.RestartNowCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.QueueRemove, parameters =>
        {
            var queueId = GetString(parameters, "queueId");
            var item = _shell.QueuedTurns.FirstOrDefault(q =>
                string.Equals(q.QueueId, queueId, StringComparison.Ordinal));
            if (item is not null && _shell.ChatPage.RemoveQueuedTurnCommand.CanExecute(item))
            {
                _shell.ChatPage.RemoveQueuedTurnCommand.Execute(item);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Sidebar.QueueSave, parameters =>
        {
            var queueId = GetString(parameters, "queueId");
            var text = GetString(parameters, "text") ?? string.Empty;
            var item = _shell.QueuedTurns.FirstOrDefault(q =>
                string.Equals(q.QueueId, queueId, StringComparison.Ordinal));
            if (item is not null)
            {
                if (!item.IsEditing && _shell.ChatPage.BeginEditQueuedTurnCommand.CanExecute(item))
                {
                    _shell.ChatPage.BeginEditQueuedTurnCommand.Execute(item);
                }

                item.DraftText = text;
                if (_shell.ChatPage.SaveQueuedTurnCommand.CanExecute(item))
                {
                    _shell.ChatPage.SaveQueuedTurnCommand.Execute(item);
                }
            }

            SchedulePushState();
            return new { ok = true };
        });
    }

    private SessionHistoryItemViewModel? FindSessionItem(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        foreach (var group in _shell.AgentRecordGroups)
        {
            var match = group.Items.FirstOrDefault(i =>
                string.Equals(i.Id, sessionId, StringComparison.Ordinal));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private void SubscribeHostEvents()
    {
        _shell.PropertyChanged += OnShellPropertyChanged;
        _shell.ComposerHarness.PropertyChanged += OnSubPropertyChanged;
        _shell.UpdateBanner.PropertyChanged += OnSubPropertyChanged;
        _shell.AgentRecordGroups.CollectionChanged += OnCollectionChanged;
        _shell.ComposerHarness.Tasks.CollectionChanged += OnCollectionChanged;
        _shell.QueuedTurns.CollectionChanged += OnCollectionChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => SchedulePushState();

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ISidebarBridgeHost.QueuedTurns))
        {
            _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
            _shell.QueuedTurns.CollectionChanged += OnCollectionChanged;
        }

        SchedulePushState();
    }

    private void OnSubPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePushState();

    public void SchedulePushState() => _pusher.Schedule();

    public object BuildStateSnapshot()
    {
        return new
        {
            enabled = true,
            isNavigationSidebarVisible = _shell.IsNavigationSidebarVisible,
            navigationSidebarToggleTooltip = _shell.NavigationSidebarToggleToolTip ?? string.Empty,
            isToolsNavExpanded = _shell.IsToolsNavExpanded,
            hasAgentRecords = _shell.HasAgentRecords,
            labels = new
            {
                newAgent = Strings.Get("Nav_NewAgent"),
                newSessionTooltip = Strings.Get("Nav_NewSessionTooltip"),
                skillHub = Strings.Get("Nav_SkillHub"),
                noAgentRecords = Strings.Get("Nav_NoAgentRecords"),
                more = Strings.Get("Nav_More"),
                knowledge = Strings.Get("Nav_Knowledge"),
                agentTeams = Strings.Get("Teams_Title"),
                teams = Strings.Get("Shell_ChatRoom"),
                athlonWeb = Strings.Get("Shell_AthlonWeb"),
                settings = Strings.Get("Chat_SettingsTooltip"),
                settingsTooltip = Strings.Get("Chat_SettingsTooltip"),
                logoutTooltip = Strings.Get("Sso_LogoutTooltip")
            },
            groups = _shell.AgentRecordGroups.Select(g => new
            {
                key = g.Key,
                title = g.Title,
                workspacePath = g.WorkspacePath ?? string.Empty,
                hasWorkspace = g.HasWorkspace,
                isRemote = g.IsRemote,
                isExpanded = g.IsExpanded,
                hasRunningSessions = g.HasRunningSessions,
                runningSessionCount = g.RunningSessionCount,
                items = g.Items.Select(item => new
                {
                    id = item.Id,
                    title = item.Title,
                    metaText = item.MetaText,
                    statusText = item.StatusText,
                    isActive = item.IsActive,
                    isRunning = item.IsRunning,
                    isPinned = _pins.IsPinned(item.Id)
                }).ToArray()
            }).ToArray(),
            queuedTurns = _shell.QueuedTurns.Select(q => new
            {
                queueId = q.QueueId,
                text = q.TextContent,
                previewText = q.PreviewText,
                imageCount = q.ImageCount
            }).ToArray(),
            showTaskPanel = _shell.ComposerHarness.ShowTaskPanel,
            tasks = _shell.ComposerHarness.Tasks.Select(t => new
            {
                id = t.Id,
                title = t.Content,
                status = t.Status
            }).ToArray(),
            account = new
            {
                isSsoUserVisible = _shell.IsSsoUserVisible,
                avatarInitial = _shell.SsoAvatarInitial ?? string.Empty,
                title = _shell.SidebarAccountTitle ?? string.Empty,
                subtitle = _shell.SidebarAccountSubtitle ?? string.Empty
            },
            update = new
            {
                visible = _shell.UpdateBanner.IsUpdateBannerVisible,
                dialogVisible = _shell.UpdateBanner.IsUpdateDialogVisible,
                tooltip = _shell.UpdateBanner.UpdateBannerText ?? string.Empty,
                isInstalling = _shell.UpdateBanner.IsInstallingUpdate,
                label = Strings.Get("Update_PillButton"),
                installingLabel = Strings.Get("Update_PillInstalling"),
                currentVersion = _shell.UpdateBanner.CurrentVersion ?? string.Empty,
                targetVersion = _shell.UpdateBanner.TargetVersion ?? string.Empty,
                status = _shell.UpdateBanner.UpdateStatus ?? "available",
                progress = _shell.UpdateBanner.DownloadProgress,
                statusMessage = _shell.UpdateBanner.StatusMessage ?? string.Empty,
                title = Strings.Get("Update_DialogTitle"),
                subtitle = Strings.Format("Update_DialogSubtitle", AppVersionInfo.ProductName),
                skipLabel = Strings.Get("Update_SkipThisVersion"),
                laterLabel = Strings.Get("Update_Later"),
                restartLabel = Strings.Get("Update_RestartNow"),
                productName = AppVersionInfo.ProductName
            }
        };
    }

    private static string? GetString(JsonElement? element, string name) =>
        JsonElementParams.GetString(element, name);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.ComposerHarness.PropertyChanged -= OnSubPropertyChanged;
        _shell.UpdateBanner.PropertyChanged -= OnSubPropertyChanged;
        _shell.AgentRecordGroups.CollectionChanged -= OnCollectionChanged;
        _shell.ComposerHarness.Tasks.CollectionChanged -= OnCollectionChanged;
        _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
    }
}
