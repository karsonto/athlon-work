using System.Windows.Threading;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Terminal;

namespace Athlon.Agent.App.Services.Terminal;

public sealed class TerminalAutomationHost : ITerminalAutomationHost
{
    private readonly WorkspacePaneViewModel _pane;
    private readonly TerminalSessionRegistry _registry;
    private readonly IAgentRunContextAccessor _runContext;

    public TerminalAutomationHost(
        WorkspacePaneViewModel pane,
        TerminalSessionRegistry registry,
        IAgentRunContextAccessor runContext)
    {
        _pane = pane;
        _registry = registry;
        _runContext = runContext;
    }

    public Task EnsureTerminalTabAsync(CancellationToken cancellationToken = default) =>
        UiDispatcherHelper.RunAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = await EnsureTerminalTabCoreAsync(cancellationToken).ConfigureAwait(true);
            EnsureReady(tab);
            _ = await WaitForSessionAsync(tab, cancellationToken).ConfigureAwait(true);
        }, cancellationToken);

    public Task<TerminalSessionInfo> GetSessionInfoAsync(CancellationToken cancellationToken = default) =>
        UiDispatcherHelper.RunAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = ResolveTargetTab() ?? await EnsureTerminalTabCoreAsync(cancellationToken).ConfigureAwait(true);
            EnsureReady(tab);
            return BuildSessionInfo(tab);
        }, cancellationToken);

    public Task SendInputAsync(string text, bool appendNewline = true, CancellationToken cancellationToken = default) =>
        UiDispatcherHelper.RunAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(text) && !appendNewline)
            {
                throw new ArgumentException("Provide text or set appendNewline to true.", nameof(text));
            }

            var tab = await EnsureTerminalTabCoreAsync(cancellationToken).ConfigureAwait(true);
            EnsureReady(tab);
            var entry = await WaitForSessionAsync(tab, cancellationToken).ConfigureAwait(true);
            TerminalInputWriter.Write(entry.Session, text, appendNewline, tab.UseWin32Input);
        }, cancellationToken);

    public Task<TerminalOutputSnapshot> ReadOutputAsync(int maxChars = 8000, CancellationToken cancellationToken = default) =>
        UiDispatcherHelper.RunAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tab = ResolveTargetTab() ?? await EnsureTerminalTabCoreAsync(cancellationToken).ConfigureAwait(true);
            EnsureReady(tab);
            _ = await WaitForSessionAsync(tab, cancellationToken).ConfigureAwait(true);
            return tab.OutputBuffer.Snapshot(maxChars);
        }, cancellationToken);

    private async Task<TerminalWorkspaceTabViewModel> EnsureTerminalTabCoreAsync(CancellationToken cancellationToken)
    {
        var sessionId = ResolveRunSessionId();
        var existing = ResolveTargetTab(sessionId);
        if (existing is not null)
        {
            // Only steal the visible ActiveTab when this bag is what the user is looking at.
            if (_pane.IsDisplayedSession(sessionId)
                && !ReferenceEquals(_pane.ActiveTab, existing))
            {
                _pane.ActiveTab = existing;
            }

            return existing;
        }

        return await _pane.AddTerminalTabAsync(
            sessionId,
            activateInUi: _pane.IsDisplayedSession(sessionId),
            cancellationToken).ConfigureAwait(true);
    }

    private static void EnsureReady(TerminalWorkspaceTabViewModel tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.StartupError))
        {
            throw new InvalidOperationException(tab.StartupError);
        }
    }

    private TerminalWorkspaceTabViewModel? ResolveTargetTab() =>
        ResolveTargetTab(ResolveRunSessionId());

    private TerminalWorkspaceTabViewModel? ResolveTargetTab(string sessionId)
    {
        var bag = _pane.GetOrCreateBag(sessionId);
        if (_pane.IsDisplayedSession(sessionId)
            && _pane.ActiveTab is TerminalWorkspaceTabViewModel active
            && bag.Tabs.Contains(active))
        {
            return active;
        }

        if (bag.ActiveTab is TerminalWorkspaceTabViewModel bagActive)
        {
            return bagActive;
        }

        return bag.Tabs.OfType<TerminalWorkspaceTabViewModel>().LastOrDefault();
    }

    private string ResolveRunSessionId()
    {
        var fromRun = _runContext.Current?.SessionId;
        if (!string.IsNullOrWhiteSpace(fromRun))
        {
            return fromRun;
        }

        var displayed = _pane.DisplayedSessionId;
        if (!string.IsNullOrWhiteSpace(displayed))
        {
            return displayed;
        }

        throw new InvalidOperationException("No agent session is available for terminal automation.");
    }

    private async Task<TerminalSessionEntry> WaitForSessionAsync(
        TerminalWorkspaceTabViewModel tab,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 50;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_registry.TryGet(tab.Id, out var entry) && entry is not null)
            {
                return entry;
            }

            // Off-screen tabs keep ConPTY on the VM when the view is unloaded.
            if (tab.Session is { } preserved && !tab.IsDisposed)
            {
                _registry.Register(tab.Id, preserved, tab.OutputBuffer);
                if (_registry.TryGet(tab.Id, out entry) && entry is not null)
                {
                    return entry;
                }
            }

            await Dispatcher.Yield(DispatcherPriority.Background);
            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }

        throw new InvalidOperationException("Terminal ConPTY session is not ready yet.");
    }

    private TerminalSessionInfo BuildSessionInfo(TerminalWorkspaceTabViewModel tab)
    {
        var attached = _registry.TryGet(tab.Id, out _) || tab.Session is not null;
        var alive = tab.Session is not null && !tab.IsDisposed;
        return new TerminalSessionInfo(tab.Title, tab.WorkingDirectory, attached, alive);
    }
}
