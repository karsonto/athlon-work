using System.Windows.Controls;

namespace Athlon.Agent.App.Views;

/// <summary>
/// Placeholder page entry for <see cref="Navigation.AppPage.Chat"/>; the actual chat timeline,
/// composer, sidebar, and workspace pane live in <see cref="MainWindow.UnifiedShellWebView"/>.
/// </summary>
public partial class ChatPageView : UserControl
{
    public ChatPageView()
    {
        InitializeComponent();
    }
}
