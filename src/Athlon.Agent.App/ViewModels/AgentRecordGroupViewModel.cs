using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class AgentRecordGroupViewModel : ObservableObject
{
    public AgentRecordGroupViewModel(
        string key,
        string title,
        bool isExpandedByDefault,
        string? workspacePath = null,
        string? activeWorkspaceId = null,
        bool isRemote = false)
    {
        Key = key;
        Title = title;
        WorkspacePath = workspacePath;
        ActiveWorkspaceId = activeWorkspaceId;
        IsRemote = isRemote;
        IsExpanded = isExpandedByDefault;
    }

    public string Key { get; }
    public string Title { get; }
    public string? WorkspacePath { get; }
    public string? ActiveWorkspaceId { get; }
    public bool IsRemote { get; }
    public ObservableCollection<SessionHistoryItemViewModel> Items { get; } = new();
    public bool HasWorkspace => !string.IsNullOrWhiteSpace(WorkspacePath);

    public bool HasRunningSessions { get; private set; }

    public int RunningSessionCount { get; private set; }

    public void ApplyRunningSummary()
    {
        var running = Items.Where(item => item.IsRunning).ToList();
        HasRunningSessions = running.Count > 0;
        RunningSessionCount = running.Count;
        OnPropertyChanged(nameof(HasRunningSessions));
        OnPropertyChanged(nameof(RunningSessionCount));
    }

    [ObservableProperty]
    private bool isExpanded;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}
