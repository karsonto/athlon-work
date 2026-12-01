using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Services.Browser;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class WorkspacePaneResolverRoutingTests
{
    [Fact]
    public void TerminalWorkspaceState_FallsBackToDisplayedBag()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = CreatePane(settings, cache);
        pane.BindDisplayedSession("display");

        var offscreen = pane.GetOrCreateBag("runner");
        offscreen.Tabs.Add(new TerminalWorkspaceTabViewModel("offscreen"));

        var state = new TerminalWorkspaceState(pane, new AgentRunContextAccessor());
        Assert.False(state.HasOpenTerminalTab);

        pane.BindDisplayedSession("runner");
        Assert.True(state.HasOpenTerminalTab);
    }

    [Fact]
    public void BrowserWorkspaceState_FallsBackToDisplayedBag()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = CreatePane(settings, cache);
        pane.BindDisplayedSession("display");
        _ = pane.AddBrowserTabAndActivate();

        var state = new BrowserWorkspaceState(pane, new AgentRunContextAccessor());
        Assert.True(state.HasOpenBrowserTab);

        pane.BindDisplayedSession("other");
        Assert.False(state.HasOpenBrowserTab);
    }

    [Fact]
    public void Resolver_GetOrCreateBag_IsolatesTabsPerSession()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = CreatePane(settings, cache);
        pane.BindDisplayedSession("a");
        var browser = pane.AddBrowserTabAndActivate();

        var bagB = pane.GetOrCreateBag("b");
        Assert.Empty(bagB.Tabs);
        Assert.Contains(browser, pane.GetOrCreateBag("a").Tabs);
    }

    private static WorkspacePaneViewModel CreatePane(AppSettings settings, SessionWorkspacePaneCache cache) =>
        new(
            new LocalizationService(),
            new StubWorkspaceContext(),
            settings,
            ssh: null!,
            cache);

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
