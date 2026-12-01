using System.Collections.ObjectModel;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services.Workspace;

/// <summary>Per-session workspace pane tab strip (Terminal / Browser / Files / …).</summary>
public sealed class SessionWorkspacePaneBag
{
    public SessionWorkspacePaneBag(string sessionId)
    {
        SessionId = sessionId;
        Tabs = new ObservableCollection<WorkspaceTabViewModel>();
    }

    public string SessionId { get; }

    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; }

    public WorkspaceTabViewModel? ActiveTab { get; set; }

    public int BrowserSerial { get; set; }

    public int TerminalSerial { get; set; }

    public string Fingerprint
    {
        get
        {
            if (Tabs.Count == 0)
            {
                return "0";
            }

            return Tabs.Count + ":" + string.Join(',', Tabs.Select(static t => t.Kind.ToString()));
        }
    }

    public void DisposeContents(TerminalSessionRegistry? registry)
    {
        foreach (var tab in Tabs.ToArray())
        {
            if (tab is TerminalWorkspaceTabViewModel)
            {
                registry?.Unregister(tab.Id);
            }

            if (tab is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        Tabs.Clear();
        ActiveTab = null;
        BrowserSerial = 0;
        TerminalSerial = 0;
    }
}
