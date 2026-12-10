using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Athlon.Agent.App.Themes;
using CommunityToolkit.Mvvm.Input;
using MaterialDesignThemes.Wpf;

namespace Athlon.Agent.App.ViewModels;

/// <summary>Thin delegates to <see cref="SshWorkspaceCoordinator"/> for XAML-facing workspace APIs.</summary>
public partial class MainShellViewModel
{
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task WorkspacePanelActionAsync() =>
        await _sshWorkspace.ConfigureLocalWorkspaceAsync().ConfigureAwait(true);

    public ContextMenu BuildRunOnMenu() => _sshWorkspace.BuildRunOnMenu();

    public ContextMenu BuildToolAccessMenu()
    {
        var menu = new ContextMenu
        {
            Style = Application.Current.TryFindResource("RunOnContextMenuStyle") as Style
        };
        var itemStyle = Application.Current.TryFindResource("RunOnMenuItemStyle") as Style;
        var approvalEnabled = _appSettings.ToolPermissions.ApprovalEnabled;

        menu.Items.Add(CreateToolAccessMenuItem(
            itemStyle,
            PackIconKind.ShieldCheck,
            _loc["Composer_ToolAccessApproval"],
            selected: approvalEnabled,
            approvalEnabled: true));
        menu.Items.Add(CreateToolAccessMenuItem(
            itemStyle,
            PackIconKind.ShieldOff,
            _loc["Composer_ToolAccessFull"],
            selected: !approvalEnabled,
            approvalEnabled: false));

        return menu;
    }

    private MenuItem CreateToolAccessMenuItem(
        Style? itemStyle,
        PackIconKind iconKind,
        string text,
        bool selected,
        bool approvalEnabled)
    {
        var item = new MenuItem
        {
            Header = CreateToolAccessRowHeader(iconKind, text, selected),
            Style = itemStyle
        };
        item.Click += (_, _) => _ = SetToolAccessAsync(approvalEnabled);
        return item;
    }

    private static UIElement CreateToolAccessRowHeader(PackIconKind iconKind, string text, bool selected)
    {
        var grid = new Grid { MinWidth = 168 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = AppPackIconHelper.Create(
            iconKind,
            size: 14,
            foreground: Application.Current?.TryFindResource("Brush.Text") as Brush ?? Brushes.Black,
            opacity: 0.88);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var label = new TextBlock
        {
            Text = text,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        if (selected)
        {
            var check = AppPackIconHelper.Create(
                PackIconKind.Check,
                size: 12,
                foreground: Application.Current?.TryFindResource("Brush.SubtleText") as Brush ?? Brushes.Gray,
                margin: new Thickness(12, 0, 0, 0),
                opacity: 0.95);
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        return grid;
    }

    private async Task SetToolAccessAsync(bool approvalEnabled)
    {
        if (_appSettings.ToolPermissions.ApprovalEnabled == approvalEnabled)
        {
            return;
        }

        _appSettings.ToolPermissions.ApprovalEnabled = approvalEnabled;
        OnPropertyChanged(nameof(ToolAccessDisplayName));
        try
        {
            await _storage.SaveSettingsAsync(_appSettings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warning("Failed to persist tool access setting: {Error}", ex.Message);
            ShowShellToast(ex.Message, ShellToastKind.Error);
        }
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ConfigureWorkspaceAsync() =>
        await _sshWorkspace.ConfigureLocalWorkspaceAsync().ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(CanDownloadWorkspaceTreeNode))]
    private Task DownloadWorkspaceTreeNodeAsync(WorkspaceTreeNodeViewModel? node) =>
        _sshWorkspace.DownloadWorkspaceTreeNodeAsync(node);

    private bool CanDownloadWorkspaceTreeNode(WorkspaceTreeNodeViewModel? node) =>
        _sshWorkspace.CanDownloadWorkspaceTreeNode(node);
}
