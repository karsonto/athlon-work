using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Bridges the React Teams configuration page to <see cref="TeamsPageViewModel"/>.
/// Run / pending-ask / Trace window stay on the host; this handler does not expose
/// <c>RunTeamGoalAsync</c>.
/// </summary>
public sealed class TeamsBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly ITeamsBridgeHost _shell;
    private readonly Dispatcher _dispatcher;
    private readonly BridgeStatePusher _pusher;

    private bool _disposed;

    public TeamsBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        ITeamsBridgeHost shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        _pusher = new BridgeStatePusher(
            "teams",
            _postJson,
            _isReady,
            BuildStateSnapshot,
            _dispatcher);

        RegisterMethods(_bridge);
        var teams = _shell.TeamsPageVm;
        teams.PropertyChanged += OnTeamsPropertyChanged;
        teams.TeamItems.CollectionChanged += OnCollectionChanged;
        teams.Members.CollectionChanged += OnCollectionChanged;
        teams.ToolOptions.CollectionChanged += OnCollectionChanged;
        teams.SkillOptions.CollectionChanged += OnCollectionChanged;
        teams.McpOptions.CollectionChanged += OnCollectionChanged;
        teams.KnowledgeOptions.CollectionChanged += OnCollectionChanged;
        teams.PreviewWorkers.CollectionChanged += OnCollectionChanged;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private TeamsPageViewModel Teams => _shell.TeamsPageVm;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync(WebBridgeMethods.Teams.GetState, _ => BuildStateSnapshot());

        bridge.Register(WebBridgeMethods.Teams.EnsureLoaded, async _ =>
        {
            await Teams.EnsureLoadedAsync().ConfigureAwait(true);
            SchedulePushState();
            return BuildStateSnapshot();
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.Select, parameters =>
        {
            var teamId = GetString(parameters, "teamId");
            if (string.IsNullOrWhiteSpace(teamId))
            {
                return new { ok = false, error = "missing teamId" };
            }

            var item = Teams.TeamItems.FirstOrDefault(team =>
                string.Equals(team.Team.Id, teamId, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                return new { ok = false, error = "team not found" };
            }

            Teams.SelectedTeamItem = item;
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Teams.Create, async _ => await RunAsync(Teams.CreateTeamCommand).ConfigureAwait(true));
        bridge.Register(WebBridgeMethods.Teams.Delete, async _ => await RunAsync(Teams.DeleteTeamCommand).ConfigureAwait(true));
        bridge.Register(WebBridgeMethods.Teams.Save, async _ => await RunAsync(Teams.SaveAllCommand).ConfigureAwait(true));

        bridge.RegisterSync(WebBridgeMethods.Teams.PatchTeam, parameters =>
        {
            if (TryGetString(parameters, "name", out var name))
            {
                Teams.EditingTeamName = name;
            }

            if (TryGetString(parameters, "description", out var description))
            {
                Teams.EditingTeamDescription = description;
            }

            if (TryGetInt(parameters, "maxParallelWorkers", out var parallel))
            {
                Teams.EditingMaxParallelWorkers = parallel;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.PatchMember, parameters =>
        {
            if (TryGetString(parameters, "name", out var name))
            {
                Teams.EditingMemberName = name;
            }

            if (TryGetString(parameters, "agentMd", out var agentMd))
            {
                Teams.EditingMemberAgentMd = agentMd;
            }

            if (TryGetString(parameters, "description", out var description))
            {
                Teams.EditingMemberDescription = description;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.SelectMember, parameters =>
        {
            var memberId = GetString(parameters, "memberId") ?? GetString(parameters, "id");
            if (string.IsNullOrWhiteSpace(memberId))
            {
                return new { ok = false, error = "missing memberId" };
            }

            var member = Teams.Members.FirstOrDefault(item =>
                string.Equals(item.Profile.Id, memberId, StringComparison.OrdinalIgnoreCase));
            if (member is null)
            {
                return new { ok = false, error = "member not found" };
            }

            if (Teams.SelectMemberCommand.CanExecute(member))
            {
                Teams.SelectMemberCommand.Execute(member);
            }
            else
            {
                Teams.SelectedMember = member;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.SelectCapabilityTab, parameters =>
        {
            var tab = GetString(parameters, "tab");
            if (!IsCapabilityTab(tab))
            {
                return new { ok = false, error = "invalid tab" };
            }

            if (Teams.SelectCapabilityTabCommand.CanExecute(tab))
            {
                Teams.SelectCapabilityTabCommand.Execute(tab);
            }
            else
            {
                Teams.ActiveCapabilityTab = tab!;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.SetCapability, parameters =>
        {
            var kind = GetString(parameters, "kind");
            var id = GetString(parameters, "id");
            if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(id))
            {
                return new { ok = false, error = "missing kind or id" };
            }

            if (!TryGetBool(parameters, "checked", out var isChecked))
            {
                return new { ok = false, error = "missing checked" };
            }

            var options = ResolveCapabilityOptions(kind);
            if (options is null)
            {
                return new { ok = false, error = "invalid kind" };
            }

            var option = options.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (option is null)
            {
                return new { ok = false, error = "capability not found" };
            }

            if (!option.IsEnabled)
            {
                return new { ok = false, error = "capability locked" };
            }

            option.IsChecked = isChecked;
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Teams.Import, async _ => await RunAsync(Teams.ImportTeamCommand).ConfigureAwait(true));
        bridge.Register(WebBridgeMethods.Teams.Export, async _ => await RunAsync(Teams.ExportSelectedTeamCommand).ConfigureAwait(true));
        bridge.Register(WebBridgeMethods.Teams.CreateSample, async _ => await RunAsync(Teams.CreateSampleTeamCommand).ConfigureAwait(true));

        // Same path as the WPF button: OpenSelectedTrace -> OpenLatestTraceAsync. Trace stays a host window.
        bridge.Register(WebBridgeMethods.Teams.OpenTrace, async _ =>
        {
            if (Teams.OpenSelectedTraceCommand.CanExecute(null))
            {
                await Teams.OpenSelectedTraceCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
            else
            {
                await Teams.OpenLatestTraceAsync().ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.SetEnabled, parameters =>
        {
            if (!TryGetBool(parameters, "enabled", out var enabled))
            {
                return new { ok = false, error = "missing enabled" };
            }

            Teams.TeamsEnabled = enabled;
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Teams.AddWorker, async _ => await RunAsync(Teams.AddWorkerCommand).ConfigureAwait(true));

        bridge.Register(WebBridgeMethods.Teams.DeleteWorker, async parameters =>
        {
            var memberId = GetString(parameters, "memberId") ?? GetString(parameters, "id");
            var member = string.IsNullOrWhiteSpace(memberId)
                ? Teams.SelectedMember
                : Teams.Members.FirstOrDefault(item =>
                    string.Equals(item.Profile.Id, memberId, StringComparison.OrdinalIgnoreCase));
            if (member is null)
            {
                return new { ok = false, error = "member not found" };
            }

            return await RunAsync(Teams.DeleteWorkerCommand, member).ConfigureAwait(true);
        });

        // Alias of shell.navigateChat — kept for older page builds.
        bridge.RegisterSync(WebBridgeMethods.Teams.NavigateChat, _ =>
        {
            _shell.CurrentPage = AppPage.Chat;
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Teams.NavigateBack, _ =>
        {
            if (_shell.NavigateBackCommand.CanExecute(null))
            {
                _shell.NavigateBackCommand.Execute(null);
            }
            else
            {
                _shell.CurrentPage = AppPage.Chat;
            }

            return new { ok = true };
        });
    }

    private async Task<object> RunAsync(IAsyncRelayCommand command, object? parameter = null)
    {
        if (!command.CanExecute(parameter))
        {
            SchedulePushState();
            return new { ok = false, error = "command unavailable" };
        }

        try
        {
            await command.ExecuteAsync(parameter).ConfigureAwait(true);
            return new { ok = true };
        }
        finally
        {
            SchedulePushState();
        }
    }

    private void OnTeamsPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePushState();

    public void SchedulePushState() => _pusher.Schedule();

    public object BuildStateSnapshot()
    {
        var teams = Teams;
        var selectedMember = teams.SelectedMember;
        return new
        {
            teamsEnabled = teams.TeamsEnabled,
            enabledBadgeText = teams.EnabledBadgeText,
            statusMessage = teams.StatusMessage,
            isBusy = teams.IsBusy,
            hasSelectedTeam = teams.HasSelectedTeam,
            selectedTeamId = teams.SelectedTeam?.Id ?? "",
            editingTeamName = teams.EditingTeamName,
            editingTeamDescription = teams.EditingTeamDescription,
            editingMaxParallelWorkers = teams.EditingMaxParallelWorkers,
            selectedMemberId = teams.SelectedProfile?.Id ?? "",
            editingMemberName = teams.EditingMemberName,
            editingMemberAgentMd = teams.EditingMemberAgentMd,
            editingMemberDescription = teams.EditingMemberDescription,
            selectedMemberRole = selectedMember?.RoleLabel ?? "",
            selectedMemberIsLeader = selectedMember?.IsLeader == true,
            isWorkerCapabilitiesEditable = teams.IsWorkerCapabilitiesEditable,
            isLeaderCapabilitiesLocked = teams.IsLeaderCapabilitiesLocked,
            canDeleteSelectedWorker = teams.CanDeleteSelectedWorker,
            activeCapabilityTab = teams.ActiveCapabilityTab,
            previewLeaderName = teams.PreviewLeaderName,
            teams = teams.TeamItems.Select(item => new
            {
                id = item.Team.Id,
                name = item.Name,
                meta = item.Meta,
                isSelected = item.IsSelected
            }).ToList(),
            members = teams.Members.Select(member => new
            {
                id = member.Profile.Id,
                displayName = member.DisplayName,
                subtitle = member.Subtitle,
                roleLabel = member.RoleLabel,
                initials = member.Initials,
                isLeader = member.IsLeader,
                isSelected = member.IsSelected,
                caps = member.Caps.Select(cap => new
                {
                    text = cap.Text,
                    isOn = cap.IsOn
                }).ToList()
            }).ToList(),
            toolOptions = MapOptions(teams.ToolOptions),
            skillOptions = MapOptions(teams.SkillOptions),
            mcpOptions = MapOptions(teams.McpOptions),
            knowledgeOptions = MapOptions(teams.KnowledgeOptions),
            previewWorkers = teams.PreviewWorkers.Select(node => new
            {
                name = node.Name
            }).ToList()
        };
    }

    private static List<object> MapOptions(IEnumerable<CapabilityOptionViewModel> options) =>
        options.Select(option => (object)new
        {
            id = option.Id,
            label = option.Label,
            isChecked = option.IsChecked,
            isEnabled = option.IsEnabled
        }).ToList();

    private IEnumerable<CapabilityOptionViewModel>? ResolveCapabilityOptions(string kind)
    {
        return kind.ToLowerInvariant() switch
        {
            "tools" or "tool" => Teams.ToolOptions,
            "skills" or "skill" => Teams.SkillOptions,
            "mcp" => Teams.McpOptions,
            "kb" or "knowledge" => Teams.KnowledgeOptions,
            _ => null
        };
    }

    private static bool IsCapabilityTab(string? tab) =>
        tab is "tools" or "skills" or "mcp" or "kb";

    private static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el))
        {
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        return null;
    }

    private static bool TryGetString(JsonElement? parameters, string name, out string value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString() ?? "";
            return true;
        }

        value = "";
        return false;
    }

    private static bool TryGetInt(JsonElement? parameters, string name, out int value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetBool(JsonElement? parameters, string name, out bool value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        var teams = _shell.TeamsPageVm;
        teams.PropertyChanged -= OnTeamsPropertyChanged;
        teams.TeamItems.CollectionChanged -= OnCollectionChanged;
        teams.Members.CollectionChanged -= OnCollectionChanged;
        teams.ToolOptions.CollectionChanged -= OnCollectionChanged;
        teams.SkillOptions.CollectionChanged -= OnCollectionChanged;
        teams.McpOptions.CollectionChanged -= OnCollectionChanged;
        teams.KnowledgeOptions.CollectionChanged -= OnCollectionChanged;
        teams.PreviewWorkers.CollectionChanged -= OnCollectionChanged;
    }
}
