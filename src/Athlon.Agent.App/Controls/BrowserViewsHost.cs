using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Controls;

/// <summary>
/// Keeps one <see cref="BrowserWorkspaceView"/> per Browser tab alive so WebView2
/// survives workspace tab switches and chat session switches. Inactive views are
/// sized to zero instead of unloaded.
/// </summary>
public sealed class BrowserViewsHost : Grid
{
    private readonly Dictionary<Guid, BrowserWorkspaceView> _views = new();
    private readonly HashSet<SessionWorkspacePaneBag> _watchedBags = [];
    private WorkspacePaneViewModel? _pane;

    public BrowserViewsHost()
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
        foreach (var bag in _watchedBags)
        {
            bag.Tabs.CollectionChanged -= OnTabsChanged;
        }

        _watchedBags.Clear();
        _pane = null;
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspacePaneViewModel.ActiveTab)
            or nameof(WorkspacePaneViewModel.Tabs)
            or nameof(WorkspacePaneViewModel.IsEmpty)
            or nameof(WorkspacePaneViewModel.IsBrowserActive))
        {
            Sync();
        }
    }

    private void OnDisplayedBagChanged(object? sender, EventArgs e) => Sync();

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    private void Sync()
    {
        if (_pane is null)
        {
            return;
        }

        WatchBags();

        var liveIds = new HashSet<Guid>();
        foreach (var bag in _pane.SnapshotBags())
        {
            foreach (var tab in bag.Tabs.OfType<BrowserWorkspaceTabViewModel>())
            {
                liveIds.Add(tab.Id);
                if (!_views.TryGetValue(tab.Id, out var view))
                {
                    view = new BrowserWorkspaceView();
                    view.BindTab(tab);
                    Children.Add(view);
                    _views[tab.Id] = view;
                }

                var active = _pane.IsDisplayedSession(bag.SessionId)
                    && ReferenceEquals(_pane.ActiveTab, tab);
                // Size to zero instead of Collapsed — WebView2 HWND airspace stays well-behaved.
                view.Width = active ? double.NaN : 0;
                view.Height = active ? double.NaN : 0;
                view.HorizontalAlignment = active ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                view.VerticalAlignment = active ? VerticalAlignment.Stretch : VerticalAlignment.Top;
                view.IsHitTestVisible = active;
                view.Opacity = active ? 1 : 0;
                Panel.SetZIndex(view, active ? 1 : 0);
            }
        }

        foreach (var orphan in _views.Keys.Where(id => !liveIds.Contains(id)).ToArray())
        {
            if (_views.Remove(orphan, out var view))
            {
                view.TearDown();
                Children.Remove(view);
            }
        }

        IsHitTestVisible = _pane.ActiveTab is BrowserWorkspaceTabViewModel;
        Visibility = _views.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WatchBags()
    {
        if (_pane is null)
        {
            return;
        }

        var live = new HashSet<SessionWorkspacePaneBag>(_pane.SnapshotBags());
        foreach (var stale in _watchedBags.Where(bag => !live.Contains(bag)).ToArray())
        {
            stale.Tabs.CollectionChanged -= OnTabsChanged;
            _watchedBags.Remove(stale);
        }

        foreach (var bag in live)
        {
            if (_watchedBags.Add(bag))
            {
                bag.Tabs.CollectionChanged += OnTabsChanged;
            }
        }
    }
}
