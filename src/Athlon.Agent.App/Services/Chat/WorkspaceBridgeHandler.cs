using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Connects the React Workspace Pane WebView to <see cref="WorkspacePaneViewModel"/> and
/// <see cref="ContextSidebarViewModel"/> (Files, Changes, Skills, launcher, tab bar), while
/// Terminal and Browser tabs remain natively hosted in WPF WebView2 slots.
/// </summary>
public sealed class WorkspaceBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;

    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public WorkspaceBridgeHandler(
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
        bridge.RegisterSync("workspace.getState", _ => BuildStateSnapshot());

        bridge.RegisterSync("workspace.selectTab", parameters =>
        {
            var id = GetString(parameters, "id");
            var tab = _shell.WorkspacePane.Tabs.FirstOrDefault(t =>
                string.Equals(t.Id.ToString(), id, StringComparison.OrdinalIgnoreCase));
            if (tab is not null)
            {
                _shell.WorkspacePane.ActiveTab = tab;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("workspace.closeTab", parameters =>
        {
            var id = GetString(parameters, "id");
            var tab = _shell.WorkspacePane.Tabs.FirstOrDefault(t =>
                string.Equals(t.Id.ToString(), id, StringComparison.OrdinalIgnoreCase));
            if (tab is not null && _shell.WorkspacePane.CloseTabCommand.CanExecute(tab))
            {
                _shell.WorkspacePane.CloseTabCommand.Execute(tab);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("workspace.openTab", async parameters =>
        {
            var kind = GetString(parameters, "kind")?.ToLowerInvariant();
            switch (kind)
            {
                case "files" when _shell.WorkspacePane.AddFilesTabCommand.CanExecute(null):
                    _shell.WorkspacePane.AddFilesTabCommand.Execute(null);
                    break;
                case "skills" when _shell.WorkspacePane.AddSkillsTabCommand.CanExecute(null):
                    _shell.WorkspacePane.AddSkillsTabCommand.Execute(null);
                    break;
                case "browser" when _shell.WorkspacePane.AddBrowserTabCommand.CanExecute(null):
                    _shell.WorkspacePane.AddBrowserTabCommand.Execute(null);
                    break;
                case "terminal" when _shell.WorkspacePane.AddTerminalTabCommand.CanExecute(null):
                    await _shell.WorkspacePane.AddTerminalTabCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;
                case "changes" when _shell.OpenChangesWorkspaceTabCommand.CanExecute(null):
                    _shell.OpenChangesWorkspaceTabCommand.Execute(null);
                    break;
                case "computeruse" when _shell.StartComputerUseOverlayCommand.CanExecute(null):
                    _shell.StartComputerUseOverlayCommand.Execute(null);
                    break;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("workspace.toggleMaximize", _ =>
        {
            if (_shell.ToggleWorkspaceMaximizedCommand.CanExecute(null))
            {
                _shell.ToggleWorkspaceMaximizedCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("workspace.expandNode", async parameters =>
        {
            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            if (node is not null && node.IsDirectory)
            {
                node.IsExpanded = !node.IsExpanded;
                if (node.IsExpanded)
                {
                    await _shell.Sidebar.ExpandWorkspaceTreeNodeAsync(node).ConfigureAwait(true);
                }

                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.Register("workspace.openFile", async parameters =>
        {
            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            if (node is not null && _shell.OpenWorkspaceTreeNodeInEditorCommand.CanExecute(node))
            {
                await _shell.OpenWorkspaceTreeNodeInEditorCommand.ExecuteAsync(node).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        bridge.RegisterSync("workspace.openInExplorer", parameters =>
        {
            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            if (node is not null && _shell.OpenWorkspaceTreeNodeInExplorerCommand.CanExecute(node))
            {
                _shell.OpenWorkspaceTreeNodeInExplorerCommand.Execute(node);
            }

            return new { ok = true };
        });

        bridge.Register("workspace.downloadNode", async parameters =>
        {
            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            if (node is not null && _shell.DownloadWorkspaceTreeNodeCommand.CanExecute(node))
            {
                await _shell.DownloadWorkspaceTreeNodeCommand.ExecuteAsync(node).ConfigureAwait(true);
            }

            return new { ok = true };
        });

        bridge.Register("workspace.deleteNode", async parameters =>
        {
            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            if (node is not null && _shell.DeleteWorkspaceItemCommand.CanExecute(node))
            {
                _shell.DeleteWorkspaceItemCommand.Execute(node);
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.Register("workspace.uploadFiles", async (parameters, additionalObjects) =>
        {
            if (!_shell.CanAcceptRemoteFileDrop)
            {
                return new { ok = false, error = "remote_upload_unavailable" };
            }

            var path = GetString(parameters, "path");
            var node = FindTreeNode(_shell.Sidebar.WorkspaceTree, path);
            var hitPath = node?.FullPath ?? path;
            var hitIsDirectory = node?.IsDirectory
                ?? (parameters.HasValue
                    && parameters.Value.TryGetProperty("isDirectory", out var isDirProp)
                    && isDirProp.ValueKind is JsonValueKind.True);

            var paths = CollectUploadPaths(additionalObjects);
            var mode = GetString(parameters, "mode")?.ToLowerInvariant();

            if (paths.Count == 0)
            {
                if (string.Equals(mode, "folder", StringComparison.Ordinal))
                {
                    var folderDialog = new OpenFolderDialog
                    {
                        Title = Strings.Get("Shell_UploadFolderDialogTitle")
                    };
                    if (folderDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(folderDialog.FolderName))
                    {
                        return new { ok = true, cancelled = true };
                    }

                    paths.Add(folderDialog.FolderName);
                }
                else
                {
                    var fileDialog = new OpenFileDialog
                    {
                        Title = Strings.Get("Shell_UploadFilesDialogTitle"),
                        Multiselect = true,
                        CheckFileExists = true
                    };
                    if (fileDialog.ShowDialog() != true || fileDialog.FileNames.Length == 0)
                    {
                        return new { ok = true, cancelled = true };
                    }

                    paths.AddRange(fileDialog.FileNames);
                }
            }

            if (paths.Count == 0)
            {
                return new { ok = true, cancelled = true };
            }

            await _shell.UploadLocalPathsToRemoteAsync(paths, hitPath, hitIsDirectory).ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true, count = paths.Count };
        });

        bridge.Register("workspace.toggleSkill", async parameters =>
        {
            var name = GetString(parameters, "name");
            var skill = _shell.Sidebar.Skills.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (skill is not null && skill.ToggleCommand.CanExecute(null))
            {
                await skill.ToggleCommand.ExecuteAsync(null).ConfigureAwait(true);
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.RegisterSync("workspace.selectChangedFile", parameters =>
        {
            var path = GetString(parameters, "path");
            if (_shell.WorkspacePane.ActiveTab is ChangesWorkspaceTabViewModel changes)
            {
                var file = changes.Files.FirstOrDefault(f =>
                    string.Equals(f.RelativePath, path, StringComparison.OrdinalIgnoreCase));
                if (file is not null)
                {
                    changes.SelectedFile = file;
                    SchedulePushState();
                }
            }

            return new { ok = true };
        });

        bridge.Register("workspace.configure", async _ =>
        {
            if (_shell.ConfigureWorkspaceCommand.CanExecute(null))
            {
                await _shell.ConfigureWorkspaceCommand.ExecuteAsync(null).ConfigureAwait(true);
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.RegisterSync("workspace.setSkillsSection", parameters =>
        {
            var section = GetString(parameters, "section")?.ToLowerInvariant();
            if (section == "mcp")
            {
                if (_shell.Sidebar.ShowMcpSectionCommand.CanExecute(null))
                {
                    _shell.Sidebar.ShowMcpSectionCommand.Execute(null);
                }
            }
            else if (_shell.Sidebar.ShowSkillsSectionCommand.CanExecute(null))
            {
                _shell.Sidebar.ShowSkillsSectionCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("workspace.setSkillFilter", parameters =>
        {
            var mode = GetString(parameters, "mode")?.ToLowerInvariant();
            switch (mode)
            {
                case "enabled":
                    _shell.Sidebar.SetSkillFilterEnabledCommand.Execute(null);
                    break;
                case "disabled":
                    _shell.Sidebar.SetSkillFilterDisabledCommand.Execute(null);
                    break;
                default:
                    _shell.Sidebar.SetSkillFilterAllCommand.Execute(null);
                    break;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("workspace.activateMcp", async parameters =>
        {
            var name = GetString(parameters, "name");
            var server = _shell.Sidebar.McpServers.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (server is not null && server.ActivateCommand.CanExecute(null))
            {
                await server.ActivateCommand.ExecuteAsync(null).ConfigureAwait(true);
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.RegisterSync("workspace.navigateSkillHub", _ =>
        {
            if (_shell.Sidebar.NavigateToSkillHubCommand.CanExecute(null))
            {
                _shell.Sidebar.NavigateToSkillHubCommand.Execute(null);
            }

            return new { ok = true };
        });

        bridge.RegisterSync("workspace.openSkillsFolder", _ =>
        {
            if (_shell.Sidebar.OpenSkillsFolderCommand.CanExecute(null))
            {
                _shell.Sidebar.OpenSkillsFolderCommand.Execute(null);
            }

            return new { ok = true };
        });
    }

    private void SubscribeHostEvents()
    {
        _shell.PropertyChanged += OnShellPropertyChanged;
        _shell.WorkspacePane.PropertyChanged += OnSubPropertyChanged;
        _shell.WorkspacePane.DisplayedBagChanged += OnBagChanged;
        _shell.WorkspacePane.Tabs.CollectionChanged += OnCollectionChanged;
        _shell.Sidebar.PropertyChanged += OnSubPropertyChanged;
        _shell.Sidebar.WorkspaceTree.CollectionChanged += OnCollectionChanged;
        _shell.Sidebar.Skills.CollectionChanged += OnCollectionChanged;
        _shell.Sidebar.McpServers.CollectionChanged += OnCollectionChanged;
        AppThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => SchedulePushState();

    private void OnBagChanged(object? sender, EventArgs e)
    {
        _shell.WorkspacePane.Tabs.CollectionChanged -= OnCollectionChanged;
        _shell.WorkspacePane.Tabs.CollectionChanged += OnCollectionChanged;
        SchedulePushState();
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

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
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("workspace", version, snapshot));
        }));
    }

    public object BuildStateSnapshot()
    {
        var pane = _shell.WorkspacePane;
        var activeTab = pane.ActiveTab;
        var changesTab = activeTab as ChangesWorkspaceTabViewModel;

        var sidebar = _shell.Sidebar;
        return new
        {
            enabled = true,
            isEmpty = pane.IsEmpty,
            isMaximized = _shell.IsWorkspaceMaximized,
            canMaximize = pane.CanMaximizeActiveTab,
            isNativeHosted = pane.IsNativeHostedTabActive,
            contentOnly = true,
            hasSessionWorkspace = _shell.HasSessionWorkspace,
            canAcceptRemoteUpload = _shell.CanAcceptRemoteFileDrop,
            activeTabId = activeTab?.Id.ToString(),
            activeTabKind = activeTab?.Kind.ToString().ToLowerInvariant(),
            skillsSection = sidebar.IsMcpSectionSelected ? "mcp" : "skills",
            skillFilter = sidebar.SkillFilterMode.ToString().ToLowerInvariant(),
            labels = new
            {
                files = Strings.Get("Context_TabFiles"),
                skills = Strings.Get("Context_TabSkills"),
                changes = Strings.Get("Context_TabChanges"),
                browser = Strings.Get("Workspace_Browser"),
                terminal = Strings.Get("Workspace_Terminal"),
                computerUse = Strings.Get("ComputerUse_MenuStart"),
                noWorkspace = Strings.Get("Shell_NoWorkspace"),
                filesEmptyHint = Strings.Get("Files_EmptyHint"),
                chooseWorkspace = Strings.Get("Shell_ChooseWorkspace"),
                skillsSection = sidebar.SkillsSectionLabel,
                mcpSection = sidebar.McpSectionLabel,
                skillFilterAll = Strings.Get("Context_SkillsFilterAll"),
                skillFilterEnabled = Strings.Get("Context_SkillsFilterEnabled"),
                skillFilterDisabled = Strings.Get("Context_SkillsFilterDisabled"),
                openSkillHub = Strings.Get("Context_OpenSkillHub"),
                openSkillsFolder = Strings.Get("Context_OpenSkillsFolder"),
                skillOn = Strings.Get("Context_SkillsFilterEnabled"),
                skillOff = Strings.Get("Context_SkillsFilterDisabled"),
                filterSkills = Strings.Get("Context_SkillsSearchPlaceholder"),
                filterMcp = Strings.Get("Context_McpSearchPlaceholder"),
                noChanges = Strings.Get("Changes_EmptyTitle"),
                noChangesHint = Strings.Get("Changes_EmptyHint"),
                downloadToLocal = Strings.Get("Context_DownloadToLocal"),
                uploadFilesHere = Strings.Get("Context_UploadFilesHere"),
                uploadFolderHere = Strings.Get("Context_UploadFolderHere"),
                openInExplorer = Strings.Get("Context_OpenInExplorer"),
                deleteItem = Strings.Get("Common_Delete"),
                dropUploadHint = Strings.Get("Context_DropUploadHint")
            },
            tabs = pane.Tabs.Select(t => new
            {
                id = t.Id.ToString(),
                kind = t.Kind.ToString().ToLowerInvariant(),
                title = t.Title,
                canClose = t.CanClose
            }).ToArray(),
            files = SerializeTreeNodes(sidebar.WorkspaceTree, 0),
            skills = sidebar.Skills.Select(s => new
            {
                name = s.Name,
                description = s.Description,
                directoryPath = s.DirectoryPath,
                isEnabled = s.IsEnabled
            }).ToArray(),
            mcpServers = sidebar.McpServers.Select(s => new
            {
                name = s.Name,
                enabled = s.Enabled,
                summary = s.Summary,
                isHealthy = s.IsHealthy,
                isWarning = s.IsWarning,
                isError = s.IsError,
                isExpanded = s.IsExpanded,
                hasTools = s.HasTools,
                tools = s.ToolNames.ToArray()
            }).ToArray(),
            changes = changesTab is null
                ? null
                : new
                {
                    headline = changesTab.Headline,
                    addedText = changesTab.AddedText,
                    removedText = changesTab.RemovedText,
                    selectedPath = changesTab.SelectedFile?.RelativePath,
                    files = changesTab.Files.Select(f => new
                    {
                        path = f.RelativePath,
                        name = f.DisplayName,
                        added = f.AddedCount,
                        removed = f.RemovedCount,
                        hasDiff = f.HasDiff,
                        iconKind = WorkspaceFileIconResolver
                            .Resolve(f.DisplayName, f.RelativePath, isDirectory: false, isPlaceholder: false)
                            .ToString()
                            .ToLowerInvariant(),
                        diffText = f.UnifiedDiffText ?? string.Empty
                    }).ToArray()
                }
        };
    }

    private object[] SerializeTreeNodes(
        IEnumerable<WorkspaceTreeNodeViewModel> nodes,
        int depth)
    {
        if (depth > 6)
        {
            return Array.Empty<object>();
        }

        var list = new List<object>();
        foreach (var node in nodes)
        {
            if (node.IsExpanderPlaceholder)
            {
                continue;
            }

            list.Add(new
            {
                name = node.Name,
                path = node.FullPath ?? string.Empty,
                isDirectory = node.IsDirectory,
                isPlaceholder = node.IsPlaceholder,
                isExpanded = node.IsExpanded,
                isRemote = node.IsRemote,
                canDownload = _shell.DownloadWorkspaceTreeNodeCommand.CanExecute(node),
                canOpenInExplorer = _shell.OpenWorkspaceTreeNodeInExplorerCommand.CanExecute(node),
                canDelete = _shell.DeleteWorkspaceItemCommand.CanExecute(node),
                iconKind = node.IconKind.ToString().ToLowerInvariant(),
                children = node.IsExpanded ? SerializeTreeNodes(node.Children, depth + 1) : Array.Empty<object>()
            });
        }

        return list.ToArray();
    }

    private static List<string> CollectUploadPaths(IReadOnlyList<object>? additionalObjects)
    {
        var paths = new List<string>();
        if (additionalObjects is null)
        {
            return paths;
        }

        foreach (var obj in additionalObjects)
        {
            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
            {
                paths.Add(file.Path);
            }
        }

        return paths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static WorkspaceTreeNodeViewModel? FindTreeNode(
        IEnumerable<WorkspaceTreeNodeViewModel> nodes,
        string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var needle = NormalizePath(path);
        foreach (var node in nodes)
        {
            if (!string.IsNullOrWhiteSpace(node.FullPath)
                && string.Equals(NormalizePath(node.FullPath), needle, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            if (node.Children.Count > 0)
            {
                var found = FindTreeNode(node.Children, path);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static string NormalizePath(string path) =>
        path.Replace('/', '\\').TrimEnd('\\');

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
        _shell.WorkspacePane.PropertyChanged -= OnSubPropertyChanged;
        _shell.WorkspacePane.DisplayedBagChanged -= OnBagChanged;
        _shell.WorkspacePane.Tabs.CollectionChanged -= OnCollectionChanged;
        _shell.Sidebar.PropertyChanged -= OnSubPropertyChanged;
        _shell.Sidebar.WorkspaceTree.CollectionChanged -= OnCollectionChanged;
        _shell.Sidebar.Skills.CollectionChanged -= OnCollectionChanged;
        _shell.Sidebar.McpServers.CollectionChanged -= OnCollectionChanged;
        AppThemeManager.ThemeChanged -= OnThemeChanged;
    }
}
