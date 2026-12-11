using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.Controls;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Views;

public partial class ChatPageView : UserControl, IChatLayoutSurface
{
    private ComposerBridgeHandler? _composerBridge;

    public ChatPageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _composerBridge?.Dispose();
        _composerBridge = null;

        if (e.NewValue is MainShellViewModel shell)
        {
            _composerBridge = new ComposerBridgeHandler(ChatWebView, shell);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _composerBridge?.Dispose();
        _composerBridge = null;
    }

    WebChatView IChatLayoutSurface.ChatWebView => ChatWebView;

    public MainWindowLayoutElements ChatLayoutElements => new()
    {
        EditorPaneColumn = EditorPaneColumn,
        EditorPaneHost = EditorPaneHost,
        EditorChatSplitter = EditorChatSplitter,
        ComposerRow = null
    };
}
