using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;

namespace Athlon.Agent.Infrastructure.Browser;

public sealed class BrowserRecordingTool(IBrowserAutomationHost host) : IAgentTool, IBrowserTool, IParallelizableAgentTool
{
    public ToolDefinition Definition { get; } = new(
        "browser_recording",
        "Read a Browser tab recording of the user's actions and every network request captured while recording, including iframes. "
        + "The user starts and stops recording from the Browser toolbar. "
        + "action=list: list recordings in this session; "
        + "action=read: read recorded steps (requires recordingId; optional offset, limit); "
        + "action=network_get: get one recorded request with full headers and bodies (requires recordingId and requestId). "
        + "Use the steps and API shapes to write UI or HTTP automation.",
        ToolSchema.Object()
            .String("action", "Recording query action.", required: true, enumValues: ["list", "read", "network_get"])
            .String("recordingId", "Recording id from action=list.", minLength: 1)
            .String("requestId", "Request id from a recorded network step (required for action=network_get).", minLength: 1)
            .Integer("offset", "Step offset for action=read.", minimum: 0)
            .Integer("limit", "Max steps to return for action=read (1-500, default 100).", minimum: 1, maximum: 500)
            .Build(),
        RequiresApproval: true);

    public Task<ToolResult> InvokeAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        BrowserToolHelper.InvokeHostAsync(async ct =>
        {
            var action = invocation.Arguments.GetString("action")?.Trim();
            switch (action)
            {
                case "list":
                {
                    var recordings = await host.ListRecordingsAsync(ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"{recordings.Count} recording(s)",
                        JsonElementFormatter.SerializeForDisplay(recordings, indented: true));
                }
                case "read":
                {
                    var recordingId = invocation.Arguments.GetString("recordingId")?.Trim();
                    if (string.IsNullOrWhiteSpace(recordingId))
                    {
                        return ToolResult.Failure("Missing recordingId", "recordingId is required for action=read.");
                    }

                    var offset = invocation.Arguments.TryGetInt32("offset", out var parsedOffset) ? parsedOffset : 0;
                    var limit = invocation.Arguments.TryGetInt32("limit", out var parsedLimit) ? parsedLimit : 100;
                    var result = await host.ReadRecordingAsync(recordingId, offset, limit, ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"{result.Steps.Count} step(s) of {result.TotalSteps} in {recordingId}",
                        JsonElementFormatter.SerializeForDisplay(result, indented: true));
                }
                case "network_get":
                {
                    var recordingId = invocation.Arguments.GetString("recordingId")?.Trim();
                    var requestId = invocation.Arguments.GetString("requestId")?.Trim();
                    if (string.IsNullOrWhiteSpace(recordingId) || string.IsNullOrWhiteSpace(requestId))
                    {
                        return ToolResult.Failure(
                            "Missing recording arguments",
                            "recordingId and requestId are required for action=network_get.");
                    }

                    var detail = await host.GetRecordingNetworkAsync(recordingId, requestId, ct).ConfigureAwait(false);
                    return ToolResult.Success(
                        $"{detail.Detail.Summary.Method} {detail.Detail.Summary.Url}",
                        JsonElementFormatter.SerializeForDisplay(detail, indented: true));
                }
                default:
                    return ToolResult.Failure(
                        "Invalid action",
                        "action must be one of: list, read, network_get.");
            }
        }, cancellationToken);
}
