using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Terminal.Pty;
using Athlon.Agent.App.Services.Workspace;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.Tests;

/// <summary>
/// Tool ↔ terminal wiring must not require WebView/xterm. These tests exercise Registry + Buffer + VT input.
/// </summary>
public sealed class TerminalToolOffscreenWiringTests
{
    [Fact]
    public void HasOpenTerminalTab_True_WhenTerminalTabExistsButNotActive()
    {
        var settings = new AppSettings();
        var cache = new SessionWorkspacePaneCache(settings, capacity: 4);
        var pane = CreatePane(settings, cache);
        pane.BindDisplayedSession("s1");

        var terminal = new TerminalWorkspaceTabViewModel("term");
        var files = new FilesWorkspaceTabViewModel("files");
        pane.Tabs.Add(terminal);
        pane.Tabs.Add(files);
        pane.ActiveTab = files;

        Assert.False(pane.IsTerminalActive);
        var state = new TerminalWorkspaceState(pane, new AgentRunContextAccessor());
        Assert.True(state.HasOpenTerminalTab);
    }

    [Fact]
    public void OffscreenSession_SendAndRead_ViaRegistryAndBuffer()
    {
        var tab = new TerminalWorkspaceTabViewModel("term") { WorkingDirectory = @"C:\work" };
        var session = new FakePtySession();
        tab.Session = session;
        tab.OutputBuffer.Attach(session);

        var registry = new TerminalSessionRegistry();
        registry.Register(tab.Id, session, tab.OutputBuffer);

        // Mimic agent path: write PTY stdin without any WebView.
        Assert.True(registry.TryGet(tab.Id, out var entry));
        TerminalInputWriter.Write(entry!.Session, "dir", appendNewline: true);
        Assert.Equal(["dir", "\r"], session.Writes);

        // Output lands in the same ring buffer tools read.
        session.Emit(" Volume in drive C\r\n");
        var snap = entry.Buffer.Snapshot(8000);
        Assert.Contains("Volume in drive C", snap.Text, StringComparison.Ordinal);

        var info = new TerminalSessionInfo(tab.Title, tab.WorkingDirectory, IsAttached: true, ProcessAlive: session.IsRunning);
        Assert.True(info.ProcessAlive);
        Assert.Equal(@"C:\work", info.WorkingDirectory);
    }

    private static WorkspacePaneViewModel CreatePane(AppSettings settings, SessionWorkspacePaneCache cache) =>
        new(
            new LocalizationService(),
            new StubWorkspaceContext(),
            settings,
            ssh: null!,
            cache);

    private sealed class FakePtySession : ITerminalPtySession
    {
        public List<string> Writes { get; } = [];
        public bool IsRunning { get; private set; } = true;
        public event Action<string>? OutputReceived;
        public event Action<int?>? Exited;

        public void Start(string commandLine, string? workingDirectory, short columns, short rows) =>
            IsRunning = true;

        public void Write(string text) => Writes.Add(text);

        public void Write(ReadOnlySpan<byte> utf8) =>
            Writes.Add(System.Text.Encoding.UTF8.GetString(utf8));

        public void Resize(short columns, short rows)
        {
        }

        public void Emit(string text) => OutputReceived?.Invoke(text);

        public void Dispose()
        {
            IsRunning = false;
            Exited?.Invoke(0);
        }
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
