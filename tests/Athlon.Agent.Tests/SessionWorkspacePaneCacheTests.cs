using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class SessionWorkspacePaneCacheTests
{
    [Fact]
    public void BindSwitch_RestoresPerSessionTabsAndActiveTab()
    {
        var cache = new SessionWorkspacePaneCache(capacity: 4);
        var bagA = cache.GetOrCreate("a");
        var bagB = cache.GetOrCreate("b");

        var browserA = new BrowserWorkspaceTabViewModel("A");
        var terminalB = new TerminalWorkspaceTabViewModel("B");
        bagA.Tabs.Add(browserA);
        bagA.ActiveTab = browserA;
        bagB.Tabs.Add(terminalB);
        bagB.ActiveTab = terminalB;

        cache.SetDisplayed("a");
        Assert.Same(browserA, cache.GetOrCreate("a").ActiveTab);
        Assert.Single(cache.GetOrCreate("a").Tabs);

        cache.SetDisplayed("b");
        Assert.Same(terminalB, cache.GetOrCreate("b").ActiveTab);
        Assert.IsType<TerminalWorkspaceTabViewModel>(cache.GetOrCreate("b").Tabs.Single());

        cache.SetDisplayed("a");
        Assert.Same(browserA, cache.GetOrCreate("a").ActiveTab);
        Assert.IsType<BrowserWorkspaceTabViewModel>(cache.GetOrCreate("a").Tabs.Single());
        Assert.Equal(2, cache.SnapshotBags().Count);
        Assert.Contains(cache.SnapshotBags(), bag => bag.Tabs.Contains(browserA));
        Assert.Contains(cache.SnapshotBags(), bag => bag.Tabs.Contains(terminalB));
    }

    [Fact]
    public void Remove_DisposesTerminalTabs()
    {
        var cache = new SessionWorkspacePaneCache(capacity: 4);
        var bag = cache.GetOrCreate("s1");
        var terminal = new TerminalWorkspaceTabViewModel("t");
        bag.Tabs.Add(terminal);

        cache.Remove("s1");
        Assert.True(terminal.IsDisposed);
        Assert.False(cache.TryGet("s1", out _));
    }

    [Fact]
    public void EvictOverflow_SkipsDisplayedAndPinned()
    {
        var cache = new SessionWorkspacePaneCache(capacity: 2);
        cache.SetDisplayed("keep-display");
        cache.GetOrCreate("keep-display").Tabs.Add(new BrowserWorkspaceTabViewModel("d"));

        cache.GetOrCreate("old");
        cache.SetPinned("pinned", pinned: true);
        cache.GetOrCreate("pinned");

        // Capacity 2 but displayed+pinned are protected, so count may exceed capacity.
        Assert.True(cache.TryGet("keep-display", out _));
        Assert.True(cache.TryGet("pinned", out _));

        // With only displayed protected, creating a third bag evicts the unprotected oldest.
        var slim = new SessionWorkspacePaneCache(capacity: 2);
        slim.SetDisplayed("a");
        slim.GetOrCreate("b");
        slim.GetOrCreate("c");

        Assert.True(slim.TryGet("a", out _));
        Assert.False(slim.TryGet("b", out _));
        Assert.True(slim.TryGet("c", out _));
    }

    [Fact]
    public void WorkspacePaneViewModel_BindDisplayedSession_SwapsTabsCollection()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = new WorkspacePaneViewModel(
            new LocalizationService(),
            new StubWorkspaceContext(),
            settings,
            ssh: null!,
            cache);

        pane.BindDisplayedSession("s-a");
        var tabA = pane.AddBrowserTabAndActivate();
        Assert.Same(tabA, pane.ActiveTab);
        Assert.Single(pane.Tabs);

        pane.BindDisplayedSession("s-b");
        Assert.Empty(pane.Tabs);
        var tabB = pane.AddBrowserTabAndActivate();
        Assert.Same(tabB, pane.ActiveTab);

        pane.BindDisplayedSession("s-a");
        Assert.Single(pane.Tabs);
        Assert.Same(tabA, pane.ActiveTab);
        Assert.DoesNotContain(tabB, pane.Tabs);
    }

    [Fact]
    public void WorkspacePaneViewModel_BindDisplayedSession_SurvivesTransientActiveTabClear()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = new WorkspacePaneViewModel(
            new LocalizationService(),
            new StubWorkspaceContext(),
            settings,
            ssh: null!,
            cache);

        pane.BindDisplayedSession("s-a");
        var tabA = pane.AddBrowserTabAndActivate();
        pane.BindDisplayedSession("s-b");
        _ = pane.AddBrowserTabAndActivate();

        pane.PropertyChanged += (_, e) =>
        {
            // Simulate ListBox TwoWay SelectedItem clearing while ItemsSource rebinds.
            if (e.PropertyName == nameof(WorkspacePaneViewModel.Tabs))
            {
                pane.ActiveTab = null;
            }
        };

        pane.BindDisplayedSession("s-a");
        Assert.Same(tabA, pane.ActiveTab);
        Assert.True(pane.TryGetBag("s-a", out var bagA));
        Assert.Same(tabA, bagA!.ActiveTab);
    }

    [Fact]
    public void EvictOverflow_KeepsBagsWithBrowserOrTerminalTabs()
    {
        var cache = new SessionWorkspacePaneCache(capacity: 2);
        cache.SetDisplayed("a");
        cache.GetOrCreate("kept").Tabs.Add(new BrowserWorkspaceTabViewModel("browser"));
        cache.GetOrCreate("empty");
        cache.GetOrCreate("c");

        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("kept", out _));
        Assert.False(cache.TryGet("empty", out _));
        Assert.True(cache.TryGet("c", out _));
    }

    private sealed class StubWorkspaceContext : IActiveWorkspaceContext
    {
        public string? RootPath { get; private set; }
        public string? DisplayName { get; private set; }
        public IReadOnlyList<string> IgnorePatterns { get; private set; } = Array.Empty<string>();
        public WorkspaceKind Kind { get; private set; } = WorkspaceKind.Local;
        public string? WorkspaceId { get; private set; }

        public void SetWorkspace(
            string? rootPath,
            string? displayName = null,
            IReadOnlyList<string>? ignorePatterns = null) =>
            SetWorkspace(rootPath, WorkspaceKind.Local, null, displayName, ignorePatterns);

        public void SetWorkspace(
            string? rootPath,
            WorkspaceKind kind,
            string? workspaceId,
            string? displayName = null,
            IReadOnlyList<string>? ignorePatterns = null)
        {
            RootPath = rootPath;
            Kind = kind;
            WorkspaceId = workspaceId;
            DisplayName = displayName;
            IgnorePatterns = ignorePatterns ?? Array.Empty<string>();
        }
    }
}
