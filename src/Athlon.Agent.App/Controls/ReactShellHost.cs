namespace Athlon.Agent.App.Controls;

/// <summary>
/// Workspace (and other non-chat) React WebView host: bridge RPC + navigation only.
/// Does not run the chat replay / timeline state machine (<see cref="WebChatView.EnableTimeline"/>).
/// </summary>
public class ReactShellHost : WebChatView
{
    public ReactShellHost()
    {
        ShellViewMode = "workspace";
        EnableTimeline = false;
    }
}
