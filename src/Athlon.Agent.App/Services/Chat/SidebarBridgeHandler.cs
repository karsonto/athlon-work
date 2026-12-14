using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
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
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;

    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public SidebarBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        RegisterMethods(_bridge);
        SubscribeHostEvents();

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("sidebar.getState", _ => BuildStateSnapshot());

        bridge.RegisterSync("sidebar.toggleSidebar", _ =>
        {
            if (_shell.ToggleNavigationSidebarCommand.CanExecute(null))
            {
                _shell.ToggleNavigationSidebarCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.newSession", _ =>
        {
            if (_shell.NewSessionCommand.CanExecute(null))
            {
                _shell.NewSessionCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.newSessionInWorkspace", parameters =>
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

        bridge.RegisterSync("sidebar.navigate", parameters =>
        {
            var target = GetString(parameters, "target");
            if (!string.IsNullOrWhiteSpace(target) && _shell.NavigateCommand.CanExecute(target))
            {
                _shell.NavigateCommand.Execute(target);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.toggleGroup", parameters =>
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

        bridge.Register("sidebar.loadSession", async parameters =>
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

        bridge.RegisterSync("sidebar.stopSession", parameters =>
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

        bridge.Register("sidebar.deleteSession", async parameters =>
        {
            var sessionId = GetString(parameters, "sessionId");
            var item = FindSessionItem(sessionId);
            if (item is not null && _shell.DeleteSessionCommand.CanExecute(item))
            {
                await _shell.DeleteSessionCommand.ExecuteAsync(item).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.toggleToolsNav", _ =>
        {
            if (_shell.ToggleToolsNavExpandedCommand.CanExecute(null))
            {
                _shell.ToggleToolsNavExpandedCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("sidebar.openAthlonWeb", async _ =>
        {
            if (_shell.OpenAthlonWebCommand.CanExecute(null))
            {
                await _shell.OpenAthlonWebCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        // Athlon Teams = chat room (Shell_ChatRoom), not the Agent Teams config page.
        bridge.Register("sidebar.openChatRoom", async _ =>
        {
            if (_shell.OpenChatRoomCommand.CanExecute(null))
            {
                await _shell.OpenChatRoomCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        bridge.Register("sidebar.deleteTaskPlan", async _ =>
        {
            if (_shell.ComposerHarness.DeleteTaskPlanCommand.CanExecute(null))
            {
                await _shell.ComposerHarness.DeleteTaskPlanCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.ssoLogout", _ =>
        {
            if (_shell.SsoLogoutCommand.CanExecute(null))
            {
                _shell.SsoLogoutCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("sidebar.installUpdate", async _ =>
        {
            if (_shell.UpdateBanner.InstallUpdateCommand.CanExecute(null))
            {
                await _shell.UpdateBanner.InstallUpdateCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("sidebar.queueRemove", parameters =>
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

        bridge.RegisterSync("sidebar.queueSave", parameters =>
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
        if (e.PropertyName is nameof(MainShellViewModel.QueuedTurns))
        {
            _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
            _shell.QueuedTurns.CollectionChanged += OnCollectionChanged;
        }

        SchedulePushState();
    }

    private void OnSubPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePushState();

    public void SchedulePushState()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var snapshot = BuildStateSnapshot();
            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("sidebar", version, snapshot));
        }));
    }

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
                    isRunning = item.IsRunning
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
                tooltip = _shell.UpdateBanner.UpdateBannerText ?? string.Empty,
                isInstalling = _shell.UpdateBanner.IsInstallingUpdate,
                label = Strings.Get("Update_PillButton"),
                installingLabel = Strings.Get("Update_PillInstalling")
            }
        };
    }

    private static string? GetString(JsonElement? element, string name)
    {
        if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.ComposerHarness.PropertyChanged -= OnSubPropertyChanged;
        _shell.UpdateBanner.PropertyChanged -= OnSubPropertyChanged;
        _shell.AgentRecordGroups.CollectionChanged -= OnCollectionChanged;
        _shell.ComposerHarness.Tasks.CollectionChanged -= OnCollectionChanged;
        _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
    }
}
