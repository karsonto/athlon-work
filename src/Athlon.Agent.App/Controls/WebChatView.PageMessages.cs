using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.App.Services.Chat;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Controls;

/// <summary>Page → host timeline / shell message dispatch (non-RPC <c>type</c> registry).</summary>
public partial class WebChatView
{
    /// <summary>Number of most recent unrecognized page message types retained for diagnostics.</summary>
    internal const int UnknownPageMessageHistoryLimit = 16;

    private Dictionary<string, Action<JsonElement, CoreWebView2WebMessageReceivedEventArgs?>>? _pageMessageHandlers;

    private readonly object _unknownPageMessageGate = new();
    private int _unknownPageMessageCount;
    private readonly Queue<string> _unknownPageMessageRecent = new();

    private Dictionary<string, Action<JsonElement, CoreWebView2WebMessageReceivedEventArgs?>> PageMessageHandlers =>
        _pageMessageHandlers ??= CreatePageMessageHandlers();

    private Dictionary<string, Action<JsonElement, CoreWebView2WebMessageReceivedEventArgs?>> CreatePageMessageHandlers()
    {
        var handlers = new Dictionary<string, Action<JsonElement, CoreWebView2WebMessageReceivedEventArgs?>>(
            StringComparer.Ordinal)
        {
            [WebBridgePageMessages.RpcRequest] = HandleRpcRequestPageMessage,
            [WebBridgePageMessages.ShellPainted] = (_, _) => ShellPainted?.Invoke(this, EventArgs.Empty),
        };

        if (!EnableTimeline)
        {
            return handlers;
        }

        handlers[WebBridgePageMessages.ReplayComplete] = (root, _) => HandleReplayCompletePageMessage(root);
        handlers[WebBridgePageMessages.RenderIssue] = (root, _) => HandleRenderIssuePageMessage(root);
        handlers[WebBridgePageMessages.SnapshotRestored] = (_, _) => _pendingSnapshotSwitch?.TrySetResult(true);
        handlers[WebBridgePageMessages.SnapshotMiss] = (_, _) => _pendingSnapshotSwitch?.TrySetResult(false);
        handlers[WebBridgePageMessages.ForkChat] = (root, _) => HandleForkChatPageMessage(root);
        handlers[WebBridgePageMessages.DeleteChat] = (root, _) => HandleDeleteChatPageMessage(root);
        handlers[WebBridgePageMessages.ExpandCompaction] = (root, _) => HandleExpandCompactionPageMessage(root);
        handlers[WebBridgePageMessages.DownloadReport] = (root, _) => HandleDownloadReportPageMessage(root);
        handlers[WebBridgePageMessages.Copy] = (root, _) => HandleCopyPageMessage(root);
        handlers[WebBridgePageMessages.PlayAudio] = (root, _) => HandlePlayAudioPageMessage(root);
        handlers[WebBridgePageMessages.StopAudio] = (_, _) => TtsController?.Stop();
        handlers[WebBridgePageMessages.Preview] = (root, _) => HandlePreviewPageMessage(root);
        handlers[WebBridgePageMessages.LoadOlder] = (_, _) => OlderMessagesRequested?.Invoke(this, EventArgs.Empty);
        handlers[WebBridgePageMessages.OpenUrl] = (root, _) => HandleOpenUrlPageMessage(root);
        handlers[WebBridgePageMessages.ToolApproval] = (root, _) => HandleToolApprovalPageMessage(root);
        handlers[WebBridgePageMessages.StopSubagent] = (root, _) => HandleStopSubagentPageMessage(root);
        handlers[WebBridgePageMessages.PlanBuild] = (_, _) => PlanBuildRequested?.Invoke(this, EventArgs.Empty);
        handlers[WebBridgePageMessages.PlanRevise] = (_, _) => PlanReviseRequested?.Invoke(this, EventArgs.Empty);
        handlers[WebBridgePageMessages.ReviewFiles] = (root, _) => HandleReviewFilesPageMessage(root);
        handlers[WebBridgePageMessages.RequestToolDetail] = (root, _) => HandleRequestToolDetailPageMessage(root);
        handlers[WebBridgePageMessages.PlanClarifySubmit] = (root, _) => HandlePlanClarifySubmitPageMessage(root);
        return handlers;
    }

    private void DispatchPageMessage(string type, JsonElement root, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (PageMessageHandlers.TryGetValue(type, out var handler))
        {
            handler(root, e);
            return;
        }

        ChatRenderTrace.Record("unknownPageMessage", $"type={type}");
        App.StartupTrace($"WebChatView ignored unknown page message type '{type}'.");
        RecordUnknownPageMessage(type);
    }

    /// <summary>
    /// Counts an unrecognized page message type and keeps the most recent ones for diagnostics.
    /// Called on the WebView2 message callback thread, so it must stay thread-safe.
    /// </summary>
    private void RecordUnknownPageMessage(string type)
    {
        lock (_unknownPageMessageGate)
        {
            _unknownPageMessageCount++;
            _unknownPageMessageRecent.Enqueue(type);
            while (_unknownPageMessageRecent.Count > UnknownPageMessageHistoryLimit)
            {
                _unknownPageMessageRecent.Dequeue();
            }
        }
    }

    /// <summary>
    /// Total unrecognized page message types seen by this view, plus the most recent ones
    /// (oldest first, at most <see cref="UnknownPageMessageHistoryLimit"/> entries).
    /// </summary>
    internal (int Count, IReadOnlyList<string> Recent) GetUnknownPageMessageStats()
    {
        lock (_unknownPageMessageGate)
        {
            return (_unknownPageMessageCount, _unknownPageMessageRecent.ToArray());
        }
    }

    private void HandleRpcRequestPageMessage(JsonElement root, CoreWebView2WebMessageReceivedEventArgs? e)
    {
        var rpcId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var rpcMethod = root.TryGetProperty("method", out var methodEl) ? methodEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(rpcId) || string.IsNullOrWhiteSpace(rpcMethod))
        {
            return;
        }

        JsonElement? clonedParams = root.TryGetProperty("params", out var paramsEl)
            ? paramsEl.Clone()
            : null;
        IReadOnlyList<object>? additionalObjects = e?.AdditionalObjects is { Count: > 0 }
            ? e.AdditionalObjects.ToArray()
            : null;
        _ = DispatchRpcRequestAsync(rpcId, rpcMethod, clonedParams, additionalObjects);
    }

    private void HandleReplayCompletePageMessage(JsonElement root)
    {
        var renderMs = 0d;
        if (root.TryGetProperty("renderMs", out var renderMsElement)
            && renderMsElement.TryGetDouble(out var parsedRenderMs))
        {
            renderMs = parsedRenderMs;
            SessionSwitchProfiler.Record(SessionSwitchPhases.JsRender, renderMs);
        }

        if (root.TryGetProperty("renderGeneration", out var generationElement)
            && generationElement.TryGetInt32(out var completedGeneration))
        {
            ChatRenderTrace.Record(
                "replayComplete",
                $"gen={completedGeneration} current={_renderGeneration} renderMs={renderMs:0.#}");
            CompleteRenderGeneration(completedGeneration, rendered: true);
        }
        else
        {
            ChatRenderTrace.Record("replayCompleteNoGen", $"current={_renderGeneration}");
        }
    }

    private static void HandleRenderIssuePageMessage(JsonElement root)
    {
        var issueKind = root.TryGetProperty("kind", out var kindElement)
            ? kindElement.GetString()
            : "unknown";
        var issueDetail = root.TryGetProperty("detail", out var detailElement)
            ? detailElement.GetString()
            : "";
        ChatRenderTrace.Record("page", $"kind={issueKind} detail={issueDetail}");
    }

    private void HandleForkChatPageMessage(JsonElement root)
    {
        var forkMessageId = root.TryGetProperty("messageId", out var forkMessageIdElement)
            ? forkMessageIdElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(forkMessageId))
        {
            ForkChatRequested?.Invoke(this, forkMessageId);
        }
    }

    private void HandleDeleteChatPageMessage(JsonElement root)
    {
        var deleteMessageId = root.TryGetProperty("messageId", out var deleteMessageIdElement)
            ? deleteMessageIdElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(deleteMessageId))
        {
            DeleteChatRequested?.Invoke(this, deleteMessageId);
        }
    }

    private void HandleExpandCompactionPageMessage(JsonElement root)
    {
        var messageId = root.TryGetProperty("messageId", out var messageIdElement)
            ? messageIdElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(messageId))
        {
            ExpandCompactionRequested?.Invoke(this, messageId);
        }
    }

    private void HandleDownloadReportPageMessage(JsonElement root)
    {
        var downloadMessageId = root.TryGetProperty("messageId", out var downloadMessageIdElement)
            ? downloadMessageIdElement.GetString()
            : null;
        var downloadFormat = root.TryGetProperty("format", out var downloadFormatElement)
            ? downloadFormatElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(downloadMessageId)
            && downloadFormat is "markdown" or "docx")
        {
            ReportDownloadRequested?.Invoke(
                this,
                new ReportDownloadRequest(downloadMessageId, downloadFormat));
        }
    }

    private static void HandleCopyPageMessage(JsonElement root)
    {
        var text = root.TryGetProperty("text", out var textElement)
            ? textElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(text))
        {
            Clipboard.SetText(text);
        }
    }

    private void HandlePlayAudioPageMessage(JsonElement root)
    {
        var ttsMessageId = root.TryGetProperty("messageId", out var ttsMessageIdElement)
            ? ttsMessageIdElement.GetString()
            : null;
        var ttsText = root.TryGetProperty("text", out var ttsTextElement)
            ? ttsTextElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(ttsMessageId) && !string.IsNullOrEmpty(ttsText))
        {
            _ = TtsController?.PlayAsync(ttsMessageId, ttsText);
        }
    }

    private void HandlePreviewPageMessage(JsonElement root)
    {
        var html = root.TryGetProperty("html", out var htmlElement)
            ? htmlElement.GetString()
            : null;
        if (!string.IsNullOrEmpty(html))
        {
            Dispatcher.BeginInvoke(
                () => Windows.HtmlPreviewWindow.Show(html, Window.GetWindow(this)),
                DispatcherPriority.Normal);
        }
    }

    private void HandleOpenUrlPageMessage(JsonElement root)
    {
        var openUrl = root.TryGetProperty("url", out var openUrlElement)
            ? openUrlElement.GetString()
            : null;
        if (!string.IsNullOrWhiteSpace(openUrl)
            && openUrl.StartsWith("athlon://team-trace", StringComparison.OrdinalIgnoreCase))
        {
            InvokeTeamTraceLink(openUrl);
            return;
        }

        RequestOpenExternalLink(openUrl);
    }

    private void HandleToolApprovalPageMessage(JsonElement root)
    {
        var toolCallId = root.TryGetProperty("toolCallId", out var toolCallIdElement)
            ? toolCallIdElement.GetString()
            : null;
        var approved = root.TryGetProperty("approved", out var approvedElement)
            && approvedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            && approvedElement.GetBoolean();
        if (!string.IsNullOrWhiteSpace(toolCallId))
        {
            ToolApprovalDecisionReceived?.Invoke(
                this,
                new ToolApprovalDecisionEventArgs(
                    toolCallId,
                    approved ? ToolApprovalDecision.Approved : ToolApprovalDecision.Denied));
        }
    }

    private void HandleStopSubagentPageMessage(JsonElement root)
    {
        var stopToolCallId = root.TryGetProperty("toolCallId", out var stopToolCallIdElement)
            ? stopToolCallIdElement.GetString()
            : null;
        if (!string.IsNullOrWhiteSpace(stopToolCallId))
        {
            SubAgentStopRequested?.Invoke(
                this,
                new SubAgentStopRequestedEventArgs(stopToolCallId));
        }
    }

    private void HandleReviewFilesPageMessage(JsonElement root)
    {
        var reviewEntryId = root.TryGetProperty("entryId", out var reviewEntryElement)
            ? reviewEntryElement.GetString()
            : null;
        var reviewPath = root.TryGetProperty("path", out var reviewPathElement)
            ? reviewPathElement.GetString()
            : null;
        if (!string.IsNullOrWhiteSpace(reviewEntryId))
        {
            ReviewFilesRequested?.Invoke(
                this,
                new ReviewFilesRequestedEventArgs(reviewEntryId, reviewPath));
        }
    }

    private void HandleRequestToolDetailPageMessage(JsonElement root)
    {
        var detailMessageId = root.TryGetProperty("messageId", out var detailMessageIdElement)
            ? detailMessageIdElement.GetString()
            : null;
        var detailToolCallId = root.TryGetProperty("toolCallId", out var detailToolCallIdElement)
            ? detailToolCallIdElement.GetString()
            : null;
        var requestId = root.TryGetProperty("requestId", out var requestIdElement)
            ? requestIdElement.GetString()
            : null;
        if (!string.IsNullOrWhiteSpace(detailMessageId)
            || !string.IsNullOrWhiteSpace(detailToolCallId))
        {
            ToolDetailRequested?.Invoke(
                this,
                new ToolDetailRequestEventArgs(detailMessageId, detailToolCallId, requestId));
        }
    }

    /// <summary>
    /// Legacy timeline clarify card. Prefer RPC <c>composer.questionSubmit</c>.
    /// Raises <see cref="PlanClarifySubmitRequested"/> so the shell can drive QuestionBar.
    /// </summary>
    private void HandlePlanClarifySubmitPageMessage(JsonElement root)
    {
        ChatRenderTrace.Record("deprecatedPageMessage", WebBridgePageMessages.PlanClarifySubmit);
        var requestId = root.TryGetProperty("requestId", out var requestIdEl)
            ? requestIdEl.GetString()
            : null;
        Dictionary<string, string[]>? answers = null;
        if (root.TryGetProperty("answers", out var answersEl) && answersEl.ValueKind == JsonValueKind.Object)
        {
            answers = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var prop in answersEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var ids = prop.Value.EnumerateArray()
                    .Select(x => x.GetString())
                    .Where(x => !string.IsNullOrEmpty(x))
                    .Cast<string>()
                    .ToArray();
                answers[prop.Name] = ids;
            }
        }

        var notes = root.TryGetProperty("notes", out var notesEl) ? notesEl.GetString() : null;
        PlanClarifySubmitRequested?.Invoke(
            this,
            new PlanClarifySubmitEventArgs(requestId, answers, notes));
    }
}
