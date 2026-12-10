using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Controls;

/// <summary>
/// Keeps one <see cref="TerminalWorkspaceView"/> per terminal tab alive so ConPTY + xterm
/// survive workspace tab switches (VS Code-style). Inactive views are sized to zero instead of unloaded.
/// </summary>
public sealed class TerminalViewsHost : Grid
{
    private readonly Dictionary<Guid, TerminalWorkspaceView> _views = new();
    private WorkspacePaneViewModel? _pane;

    public TerminalViewsHost()
    {
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => AttachPane(DataContext as WorkspacePaneViewModel
            ?? (DataContext as MainShellViewModel)?.WorkspacePane);
        Unloaded += (_, _) => DetachPane();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var pane = e.NewValue as WorkspacePaneViewModel
            ?? (e.NewValue as MainShellViewModel)?.WorkspacePane;
        AttachPane(pane);
    }

    private void AttachPane(WorkspacePaneViewModel? pane)
    {
        if (ReferenceEquals(_pane, pane))
        {
            Sync();
            return;
        }

        DetachPane();
        _pane = pane;
        if (_pane is null)
        {
            return;
        }

        _pane.PropertyChanged += OnPanePropertyChanged;
        _pane.DisplayedBagChanged += OnDisplayedBagChanged;
        if (_pane.Tabs is INotifyCollectionChanged tabs)
        {
            tabs.CollectionChanged += OnTabsChanged;
        }

        Sync();
    }

    private void DetachPane()
    {
        if (_pane is null)
        {
            return;
        }

        _pane.PropertyChanged -= OnPanePropertyChanged;
        _pane.DisplayedBagChanged -= OnDisplayedBagChanged;
        if (_pane.Tabs is INotifyCollectionChanged tabs)
        {
            tabs.CollectionChanged -= OnTabsChanged;
        }

        _pane = null;
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspacePaneViewModel.ActiveTab)
            or nameof(WorkspacePaneViewModel.Tabs)
            or nameof(WorkspacePaneViewModel.IsEmpty))
        {
            Sync();
        }
    }

    private void OnDisplayedBagChanged(object? sender, EventArgs e)
    {
        if (_pane?.Tabs is INotifyCollectionChanged tabs)
        {
            tabs.CollectionChanged -= OnTabsChanged;
            tabs.CollectionChanged += OnTabsChanged;
        }

        Sync();
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    private void Sync()
    {
        if (_pane is null)
        {
            return;
        }

        var liveIds = new HashSet<Guid>();
        foreach (var tab in _pane.Tabs.OfType<TerminalWorkspaceTabViewModel>())
        {
            liveIds.Add(tab.Id);
            if (!_views.TryGetValue(tab.Id, out var view))
            {
                view = new TerminalWorkspaceView();
                view.BindTab(tab);
                Children.Add(view);
                _views[tab.Id] = view;
            }

            var active = ReferenceEquals(_pane.ActiveTab, tab);
            // Size to zero instead of Collapsed — WebView2 HWND airspace stays well-behaved.
            view.Width = active ? double.NaN : 0;
            view.Height = active ? double.NaN : 0;
            view.HorizontalAlignment = active ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            view.VerticalAlignment = active ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            view.IsHitTestVisible = active;
            view.Opacity = active ? 1 : 0;
            Panel.SetZIndex(view, active ? 1 : 0);
        }

        foreach (var orphan in _views.Keys.Where(id => !liveIds.Contains(id)).ToArray())
        {
            if (_views.Remove(orphan, out var view))
            {
                view.TearDown();
                Children.Remove(view);
            }
        }

        // Keep the host laid out when any terminal view exists so WebView2 HWNDs are not
        // Collapsed (airspace). Inactive / non-terminal selection already uses size-zero views.
        IsHitTestVisible = _pane.ActiveTab is TerminalWorkspaceTabViewModel;
        Visibility = _views.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
