namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Page → host message <c>type</c> values on the timeline / shell WebMessage pipe
/// (not RPC methods). Keep names stable; unknown types must be logged, not dropped silently.
/// </summary>
public static class WebBridgePageMessages
{
    public const string RpcRequest = "rpcRequest";
    public const string ReplayComplete = "replayComplete";
    public const string RenderIssue = "renderIssue";
    public const string ShellPainted = "shellPainted";
    public const string SnapshotRestored = "snapshotRestored";
    public const string SnapshotMiss = "snapshotMiss";
    public const string ForkChat = "forkChat";
    public const string DeleteChat = "deleteChat";
    public const string ExpandCompaction = "expandCompaction";
    public const string DownloadReport = "downloadReport";
    public const string Copy = "copy";
    public const string PlayAudio = "playAudio";
    public const string StopAudio = "stopAudio";
    public const string Preview = "preview";
    public const string LoadOlder = "loadOlder";
    public const string OpenUrl = "openUrl";
    public const string ToolApproval = "toolApproval";
    public const string StopSubagent = "stopSubagent";
    public const string PlanBuild = "planBuild";
    public const string PlanRevise = "planRevise";
    public const string ReviewFiles = "reviewFiles";
    public const string RequestToolDetail = "requestToolDetail";

    /// <summary>
    /// Legacy timeline clarify submit. Prefer <see cref="WebBridgeMethods.Composer.QuestionSubmit"/>.
    /// Still accepted so older cards do not silently no-op.
    /// </summary>
    public const string PlanClarifySubmit = "planClarifySubmit";
}
