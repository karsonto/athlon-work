using Athlon.Agent.App.Controls;

namespace Athlon.Agent.App.Views;

public partial class WorkspacePaneView : System.Windows.Controls.UserControl
{
    public WorkspacePaneView()
    {
        InitializeComponent();
    }

    /// <summary>React WebView that hosts Files / Skills / Changes panels.</summary>
    public WebChatView ReactHost => WorkspaceReactView;
}
