using Athlon.Agent.App.Controls;
using Athlon.Agent.App.Services.Chat;

namespace Athlon.Agent.App.Views;

public partial class WorkspacePaneView : System.Windows.Controls.UserControl
{
    public WorkspacePaneView()
    {
        InitializeComponent();
    }

    /// <summary>React WebView that hosts Files / Skills / Changes panels (no chat timeline).</summary>
    public IReactShellHost ReactHost => WorkspaceReactView;
}
