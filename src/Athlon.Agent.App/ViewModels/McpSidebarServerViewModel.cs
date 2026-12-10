using System.Collections.ObjectModel;
using Athlon.Agent.App.Resources;
using Athlon.Agent.Mcp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class McpSidebarServerViewModel : ObservableObject
{
    private readonly Func<string, Task>? _onActivate;

    public McpSidebarServerViewModel(
        string name,
        bool enabled,
        McpServerStatus? status,
        bool isExpanded = false,
        Func<string, Task>? onActivate = null)
    {
        Name = name;
        Enabled = enabled;
        RuntimeState = enabled ? status?.State ?? McpConnectionState.Connecting : McpConnectionState.Disabled;
        Summary = BuildSummary(enabled, status);
        ToolNames = new ObservableCollection<string>(
            enabled && status?.State == McpConnectionState.Connected
                ? status.Tools.Select(tool => tool.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                : Array.Empty<string>());
        IsExpanded = isExpanded && ToolNames.Count > 0;
        _onActivate = onActivate;
    }

    public string Name { get; }
    public bool Enabled { get; }
    public McpConnectionState RuntimeState { get; }
    public string Summary { get; }
    public ObservableCollection<string> ToolNames { get; }
    public bool HasTools => ToolNames.Count > 0;
    public bool IsDisabled => !Enabled;
    public bool IsHealthy => Enabled && RuntimeState == McpConnectionState.Connected;
    public bool IsWarning => Enabled && RuntimeState != McpConnectionState.Connected;
    public bool IsError => Enabled && RuntimeState == McpConnectionState.Error;
    public string Chevron => IsExpanded ? "▾" : "▸";
    public string ExpandLabel => IsExpanded
        ? Strings.Get("Context_McpCollapse")
        : Strings.Get("Context_McpExpand");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron))]
    [NotifyPropertyChangedFor(nameof(ExpandLabel))]
    private bool isExpanded;

    [RelayCommand]
    private void ToggleExpanded()
    {
        if (HasTools)
        {
            IsExpanded = !IsExpanded;
        }
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ActivateAsync()
    {
        if (_onActivate is null || string.IsNullOrWhiteSpace(Name))
        {
            return;
        }

        await _onActivate(Name).ConfigureAwait(true);
    }

    private static string BuildSummary(bool enabled, McpServerStatus? status)
    {
        if (!enabled)
        {
            return Strings.Get("Context_McpStatusDisabled");
        }

        return status?.State switch
        {
            McpConnectionState.Connected => Strings.Format("Context_McpStatusConnected", status.Tools.Count),
            McpConnectionState.Error => string.IsNullOrWhiteSpace(status.LastError)
                ? Strings.Get("Context_McpStatusError")
                : Strings.Get("Context_McpStatusError") + " · " + status.LastError.Trim(),
            McpConnectionState.Connecting => Strings.Get("Context_McpStatusConnecting"),
            _ => Strings.Get("Context_McpStatusNotConnected")
        };
    }
}
