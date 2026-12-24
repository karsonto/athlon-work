using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure.Ssh;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class WorkspacePaneViewModel : ObservableObject, IWorkspacePaneResolver
{
    private readonly ILocalizationService _loc;
    private readonly IActiveWorkspaceContext _workspaceContext;
    private readonly AppSettings _appSettings;
    private readonly SshWorkspaceConnectionService _ssh;
    private readonly SessionWorkspacePaneCache _cache;
    private readonly TerminalSessionRegistry? _terminalRegistry;
    private readonly SessionRuntimeStore? _runtime;
    private SessionWorkspacePaneBag _bag;
    private NotifyCollectionChangedEventHandler? _tabsChangedHandler;
    private bool _suppressActiveTabBagWrite;
    private int _bindGeneration;

    public WorkspacePaneViewModel(
        ILocalizationService localization,
        IActiveWorkspaceContext workspaceContext,
        AppSettings appSettings,
        SshWorkspaceConnectionService ssh,
        SessionWorkspacePaneCache cache,
        TerminalSessionRegistry? terminalRegistry = null,
        SessionRuntimeStore? runtime = null)
    {
        _loc = localization;
        _workspaceContext = workspaceContext;
        _appSettings = appSettings;
        _ssh = ssh;
        _cache = cache;
        _terminalRegistry = terminalRegistry;
        _runtime = runtime;
        // Unbound placeholder until MainShell calls BindDisplayedSession.
        _bag = new SessionWorkspacePaneBag(string.Empty);
        AttachTabsListener(_bag);
    }

    public event EventHandler? DisplayedBagChanged;

    public string? DisplayedSessionId => _cache.DisplayedSessionId;

    public ObservableCollection<WorkspaceTabViewModel> Tabs => _bag.Tabs;

    [ObservableProperty]
    private WorkspaceTabViewModel? activeTab;

    [ObservableProperty]
    private bool isAddMenuOpen;

    public bool HasTabs => Tabs.Count > 0;

    public bool IsEmpty => Tabs.Count == 0;

    public bool CanMaximizeActiveTab =>
        ActiveTab?.Kind is WorkspaceTabKind.Browser or WorkspaceTabKind.Terminal;

    /// <summary>True when the active workspace tab is a Terminal (hosted by <c>TerminalViewsHost</c>).</summary>
    public bool IsTerminalActive => ActiveTab is TerminalWorkspaceTabViewModel;

    /// <summary>True when the active workspace tab is a native WebView2 Browser tab.</summary>
    public bool IsBrowserActive => ActiveTab is BrowserWorkspaceTabViewModel;

    /// <summary>True when the active workspace tab requires a native WPF WebView2 host slot.</summary>
    public bool IsNativeHostedTabActive => IsTerminalActive || IsBrowserActive;

    /// <summary>
    /// True when Files / Skills / Changes should render in the React workspace WebView
    /// (Browser / Terminal / empty launcher stay WPF).
    /// </summary>
    public bool IsReactContentTabActive =>
        ActiveTab?.Kind is WorkspaceTabKind.Files or WorkspaceTabKind.Skills or WorkspaceTabKind.Changes;

    partial void OnActiveTabChanged(WorkspaceTabViewModel? value)
    {
        IsAddMenuOpen = false;
        // While swapping bags, the ListBox TwoWay SelectedItem binding can transiently write null
        // into ActiveTab; never let that clobber the session bag's restored selection.
        if (!_suppressActiveTabBagWrite)
        {
            _bag.ActiveTab = value;
        }

        OnPropertyChanged(nameof(CanMaximizeActiveTab));
        OnPropertyChanged(nameof(IsTerminalActive));
        OnPropertyChanged(nameof(IsBrowserActive));
        OnPropertyChanged(nameof(IsNativeHostedTabActive));
        OnPropertyChanged(nameof(IsReactContentTabActive));
    }

    public SessionWorkspacePaneBag GetOrCreateBag(string sessionId) =>
        _cache.GetOrCreate(sessionId);

    public bool TryGetBag(string sessionId, out SessionWorkspacePaneBag? bag) =>
        _cache.TryGet(sessionId, out bag);

    /// <summary>Cached per-session tab bags, including sessions that are not currently displayed.</summary>
    public IReadOnlyList<SessionWorkspacePaneBag> SnapshotBags() => _cache.SnapshotBags();

    public bool IsDisplayedSession(string sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId)
        && string.Equals(sessionId, DisplayedSessionId, StringComparison.Ordinal);

    /// <summary>Switches the facade onto the bag for <paramref name="sessionId"/>.</summary>
    public void BindDisplayedSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var bindGeneration = ++_bindGeneration;

        // Persist the visible selection onto the outgoing bag before swapping collections.
        if (!string.IsNullOrWhiteSpace(_bag.SessionId))
        {
            _bag.ActiveTab = ActiveTab;
        }

        _cache.SetDisplayed(sessionId);
        var next = _cache.GetOrCreate(sessionId);
        var restoreTab = next.ActiveTab;
        if (restoreTab is not null && !next.Tabs.Contains(restoreTab))
        {
            restoreTab = next.Tabs.LastOrDefault();
            next.ActiveTab = restoreTab;
        }
        else if (restoreTab is null && next.Tabs.Count > 0)
        {
            restoreTab = next.Tabs[0];
            next.ActiveTab = restoreTab;
        }

        if (ReferenceEquals(_bag, next))
        {
            RestoreActiveTab(restoreTab, bindGeneration);
            NotifyBagSurfaceChanged();
            return;
        }

        _suppressActiveTabBagWrite = true;
        try
        {
            DetachTabsListener(_bag);
            _bag = next;
            AttachTabsListener(_bag);
            // Notify Tabs first so ItemsSource swaps, then set SelectedItem while bag writes are
            // suppressed so a transient null from the ListBox cannot erase next.ActiveTab.
            OnPropertyChanged(nameof(Tabs));
            ActiveTab = restoreTab;
            NotifyBagSurfaceChanged();
        }
        finally
        {
            _suppressActiveTabBagWrite = false;
        }

        // After the ListBox finishes its TwoWay pass, force the bag's tab back onto ActiveTab.
        RestoreActiveTab(restoreTab, bindGeneration);
        DisplayedBagChanged?.Invoke(this, EventArgs.Empty);
        App.StartupTrace($"Workspace pane bound session={sessionId} fingerprint={_bag.Fingerprint}");
    }

    private void RestoreActiveTab(WorkspaceTabViewModel? restoreTab, int bindGeneration)
    {
        if (bindGeneration != _bindGeneration)
        {
            return;
        }

        if (!ReferenceEquals(ActiveTab, restoreTab))
        {
            _suppressActiveTabBagWrite = true;
            try
            {
                ActiveTab = restoreTab;
            }
            finally
            {
                _suppressActiveTabBagWrite = false;
            }
        }

        if (restoreTab is not null)
        {
            _bag.ActiveTab = restoreTab;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (bindGeneration != _bindGeneration)
            {
                return;
            }

            if (restoreTab is not null
                && _bag.Tabs.Contains(restoreTab)
                && !ReferenceEquals(ActiveTab, restoreTab))
            {
                _suppressActiveTabBagWrite = true;
                try
                {
                    ActiveTab = restoreTab;
                }
                finally
                {
                    _suppressActiveTabBagWrite = false;
                }

                _bag.ActiveTab = restoreTab;
            }

            NotifyBagSurfaceChanged();
        }, DispatcherPriority.Loaded);
    }

    public void RemoveSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        var wasDisplayed = IsDisplayedSession(sessionId);
        _cache.Remove(sessionId);
        if (!wasDisplayed)
        {
            // Cached bag dropped: BrowserViewsHost must tear down the kept WebView2.
            DisplayedBagChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Deleted the visible session: clear facade until SwitchDisplayedSession rebinds.
        DetachTabsListener(_bag);
        _bag = new SessionWorkspacePaneBag(string.Empty);
        AttachTabsListener(_bag);
        OnPropertyChanged(nameof(Tabs));
        ActiveTab = null;
        NotifyBagSurfaceChanged();
        DisplayedBagChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSessionPinned(string sessionId, bool pinned) =>
        _cache.SetPinned(sessionId, pinned);

    [RelayCommand]
    private void AddFilesTab()
    {
        var existing = Tabs.OfType<FilesWorkspaceTabViewModel>().FirstOrDefault();
        if (existing is not null)
        {
            ActiveTab = existing;
            IsAddMenuOpen = false;
            return;
        }

        var tab = new FilesWorkspaceTabViewModel(_loc["Context_TabFiles"]);
        Tabs.Add(tab);
        ActiveTab = tab;
        IsAddMenuOpen = false;
    }

    [RelayCommand]
    private void AddSkillsTab()
    {
        var existing = Tabs.OfType<SkillsWorkspaceTabViewModel>().FirstOrDefault();
        if (existing is not null)
        {
            ActiveTab = existing;
            IsAddMenuOpen = false;
            return;
        }

        var tab = new SkillsWorkspaceTabViewModel(_loc["Context_TabSkills"]);
        Tabs.Add(tab);
        ActiveTab = tab;
        IsAddMenuOpen = false;
    }

    /// <summary>Creates a Browser tab for <paramref name="url"/> on the displayed session.</summary>
    public BrowserWorkspaceTabViewModel OpenUrlInBrowserTab(string url) =>
        OpenUrlInBrowserTab(url, DisplayedSessionIdRequired(), activateInUi: true);

    public BrowserWorkspaceTabViewModel OpenUrlInBrowserTab(string url, string sessionId, bool activateInUi)
    {
        var normalized = BrowserWorkspaceTabViewModel.NormalizeUrl(url);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("A valid http(s) or file:// URL is required.", nameof(url));
        }

        var bag = _cache.GetOrCreate(sessionId);
        bag.BrowserSerial++;
        var title = bag.BrowserSerial <= 1
            ? _loc["Workspace_Browser"]
            : string.Format(_loc["Workspace_BrowserN"], bag.BrowserSerial);
        var tab = new BrowserWorkspaceTabViewModel(title, normalized);
        bag.Tabs.Add(tab);
        bag.ActiveTab = tab;
        if (activateInUi && IsDisplayedSession(sessionId))
        {
            ActiveTab = tab;
            IsAddMenuOpen = false;
        }

        return tab;
    }

    [RelayCommand]
    private void AddBrowserTab() => AddBrowserTabAndActivate();

    /// <summary>Creates a Browser tab on the displayed session and activates it.</summary>
    public BrowserWorkspaceTabViewModel AddBrowserTabAndActivate() =>
        AddBrowserTab(DisplayedSessionIdRequired(), activateInUi: true);

    public BrowserWorkspaceTabViewModel AddBrowserTab(string sessionId, bool activateInUi)
    {
        var bag = _cache.GetOrCreate(sessionId);
        bag.BrowserSerial++;
        var title = bag.BrowserSerial <= 1
            ? _loc["Workspace_Browser"]
            : string.Format(_loc["Workspace_BrowserN"], bag.BrowserSerial);
        var tab = new BrowserWorkspaceTabViewModel(title);
        bag.Tabs.Add(tab);
        bag.ActiveTab = tab;
        if (activateInUi && IsDisplayedSession(sessionId))
        {
            ActiveTab = tab;
            IsAddMenuOpen = false;
        }

        return tab;
    }

    [RelayCommand]
    private Task AddTerminalTab(CancellationToken cancellationToken) =>
        AddTerminalTabAndActivateAsync(cancellationToken);

    /// <summary>Creates a Terminal tab on the displayed session and activates it.</summary>
    public Task<TerminalWorkspaceTabViewModel> AddTerminalTabAndActivateAsync(
        CancellationToken cancellationToken = default) =>
        AddTerminalTabAsync(DisplayedSessionIdRequired(), activateInUi: true, cancellationToken);

    public async Task<TerminalWorkspaceTabViewModel> AddTerminalTabAsync(
        string sessionId,
        bool activateInUi,
        CancellationToken cancellationToken = default)
    {
        var workspace = ResolveWorkspaceContext(sessionId);
        var launch = await WorkspaceTerminalBootstrap.PrepareAsync(
            _appSettings,
            workspace,
            _ssh,
            cancellationToken).ConfigureAwait(true);
        var bag = _cache.GetOrCreate(sessionId);
        bag.TerminalSerial++;
        var title = BuildTerminalTitle(bag, launch);
        var tab = new TerminalWorkspaceTabViewModel(title, launch.WorkingDirectory);
        WorkspaceTerminalBootstrap.Apply(tab, launch);
        bag.Tabs.Add(tab);
        bag.ActiveTab = tab;
        if (activateInUi && IsDisplayedSession(sessionId))
        {
            ActiveTab = tab;
            IsAddMenuOpen = false;
        }

        return tab;
    }

    private string BuildTerminalTitle(SessionWorkspacePaneBag bag, TerminalLaunch launch)
    {
        if (launch.IsRemote && !string.IsNullOrWhiteSpace(launch.RemoteHost))
        {
            return bag.TerminalSerial <= 1
                ? launch.RemoteHost!
                : $"{launch.RemoteHost} {bag.TerminalSerial}";
        }

        return bag.TerminalSerial <= 1
            ? _loc["Workspace_Terminal"]
            : string.Format(_loc["Workspace_TerminalN"], bag.TerminalSerial);
    }

    /// <summary>Opens or focuses the single Changes tab on the displayed session.</summary>
    public void ShowChanges(IReadOnlyList<ModifiedFileViewModel> files, string? selectedPath, string? sourceEntryId = null)
    {
        var sessionId = DisplayedSessionIdRequired();
        var bag = _cache.GetOrCreate(sessionId);
        var existing = bag.Tabs.OfType<ChangesWorkspaceTabViewModel>().FirstOrDefault();
        if (existing is null)
        {
            existing = new ChangesWorkspaceTabViewModel(_loc["Context_TabChanges"]);
            bag.Tabs.Add(existing);
        }

        existing.Show(
            files,
            selectedPath,
            sourceEntryId,
            _workspaceContext.RootPath,
            _workspaceContext.Kind,
            focusPath: !string.IsNullOrWhiteSpace(selectedPath));
        bag.ActiveTab = existing;
        if (IsDisplayedSession(sessionId))
        {
            ActiveTab = existing;
            IsAddMenuOpen = false;
        }
    }

    /// <summary>Replaces the open changes list when the same turn publishes more files.</summary>
    public void RefreshChanges(string sourceEntryId, IReadOnlyList<ModifiedFileViewModel> files)
    {
        var existing = Tabs.OfType<ChangesWorkspaceTabViewModel>().FirstOrDefault();
        if (existing is null
            || !string.Equals(existing.SourceEntryId, sourceEntryId, StringComparison.Ordinal))
        {
            return;
        }

        existing.Show(
            files,
            existing.SelectedFile?.RelativePath,
            sourceEntryId,
            _workspaceContext.RootPath,
            _workspaceContext.Kind,
            focusPath: false);
    }

    [RelayCommand]
    private void ToggleAddMenu() => IsAddMenuOpen = !IsAddMenuOpen;

    [RelayCommand]
    private void CloseTab(WorkspaceTabViewModel? tab)
    {
        if (tab is null || !tab.CanClose)
        {
            return;
        }

        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        var wasActive = ReferenceEquals(ActiveTab, tab);
        Tabs.RemoveAt(index);
        if (wasActive)
        {
            // Switch selection first; TerminalViewsHost tears down the view when the tab leaves Tabs.
            ActiveTab = Tabs.Count == 0
                ? null
                : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
        }

        if (tab is TerminalWorkspaceTabViewModel)
        {
            _terminalRegistry?.Unregister(tab.Id);
        }

        if (tab is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private IActiveWorkspaceContext ResolveWorkspaceContext(string sessionId)
    {
        if (IsDisplayedSession(sessionId))
        {
            return _workspaceContext;
        }

        if (_runtime is not null
            && _runtime.TryGetEntry(sessionId, out var entry)
            && entry.Session is not null)
        {
            return SessionWorkspaceContextFactory.FromSession(entry.Session, _appSettings);
        }

        return _workspaceContext;
    }

    private string DisplayedSessionIdRequired()
    {
        var id = DisplayedSessionId;
        if (!string.IsNullOrWhiteSpace(id))
        {
            return id;
        }

        if (!string.IsNullOrWhiteSpace(_bag.SessionId))
        {
            return _bag.SessionId;
        }

        throw new InvalidOperationException("Workspace pane is not bound to a session yet.");
    }

    private void AttachTabsListener(SessionWorkspacePaneBag bag)
    {
        _tabsChangedHandler = (_, _) => NotifyBagSurfaceChanged();
        bag.Tabs.CollectionChanged += _tabsChangedHandler;
    }

    private void DetachTabsListener(SessionWorkspacePaneBag bag)
    {
        if (_tabsChangedHandler is not null)
        {
            bag.Tabs.CollectionChanged -= _tabsChangedHandler;
            _tabsChangedHandler = null;
        }
    }

    private void NotifyBagSurfaceChanged()
    {
        OnPropertyChanged(nameof(HasTabs));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanMaximizeActiveTab));
        OnPropertyChanged(nameof(IsTerminalActive));
    }
}
