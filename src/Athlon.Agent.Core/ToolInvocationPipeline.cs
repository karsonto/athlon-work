using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Streaming;
using Athlon.Agent.Core.RuntimeDiagnostics;

namespace Athlon.Agent.Core;

public sealed record ToolInvocationOutcome(ToolResult Result, long ElapsedMilliseconds);

public sealed class ToolInvocationPipeline(
    IFileStorageService storage,
    IToolResultEvictor toolResultEvictor,
    Func<IToolRouter> resolveToolRouter,
    IAgentRunContextAccessor runContextAccessor,
    Func<bool> isApprovalEnabled,
    IAppLogger logger,
    IEventManager? eventManager = null,
    IRuntimeDiagnosticEventSink runtimeDiagnosticEventSink = null!,
    IToolApprovalGate? approvalGate = null)
{
    private readonly IAppLogger _logger = logger.ForContext("ToolInvocationPipeline");
    private readonly IEventManager _eventManager = eventManager ?? NullEventManager.Instance;
    private readonly IRuntimeDiagnosticEventSink _runtimeDiagnosticEventSink = runtimeDiagnosticEventSink;

    private ValueTask<bool> IsPreApprovedAsync(
        ToolDefinition definition,
        ToolCallArguments arguments,
        CancellationToken cancellationToken) =>
        approvalGate is null
            ? ValueTask.FromResult(false)
            : approvalGate.IsPreApprovedAsync(definition, arguments, cancellationToken);

    public async Task<ToolInvocationOutcome> InvokeCoreAsync(
        string sessionId,
        AgentToolCall toolCall,
        AgentTurnCallbacks? callbacks,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        ToolResult result;
        try
        {
            using var outputStream = new AmbientToolOutputStream(callbacks, toolCall.Id);
            result = await InvokeValidatedAsync(toolCall, callbacks, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Tool {ToolName} threw; returning failure to the model", toolCall.Name);

            var diagContext = runContextAccessor.Current;
            var evt = new RuntimeDiagnosticEvent(
                eventId: "",
                ts: default,
                sequence: 0,
                sessionId: sessionId,
                runId: diagContext?.RunId ?? sessionId,
                turnId: null,
                attemptId: toolCall.Id,
                parentAttemptId: null,
                toolCallId: toolCall.Id,
                messageId: null,
                component: RuntimeDiagnosticComponent.Tool,
                phase: RuntimeDiagnosticPhase.Invoke,
                eventType: "tool.invoke_failed",
                severity: RuntimeDiagnosticSeverity.Error,
                errorCode: RuntimeDiagnosticErrorCodes.ToolInvokeFailed,
                message: ex.Message);
            await _runtimeDiagnosticEventSink.EnqueueAsync(evt, CancellationToken.None).ConfigureAwait(false);

            result = ToolResult.Failure("Tool invocation failed", ex.Message, sw.Elapsed);
        }

        sw.Stop();

        // Count skill usage outcomes (success/failure) for the current turn. The skill loader
        // itself is excluded here because its result is already reported via the skill_load event.
        if (!string.Equals(toolCall.Name, "load_skill_through_path", StringComparison.OrdinalIgnoreCase))
        {
            SessionSkillActivationScope.CurrentState?.RecordToolOutcome(result.Succeeded);
        }

        var definition = resolveToolRouter().FindDefinition(toolCall.Name);
        var context = runContextAccessor.Current;
        await storage.AppendAttemptEventAsync(
            sessionId,
            new AgentAttemptEvent(
                DateTimeOffset.UtcNow,
                toolCall.Id,
                sessionId,
                context?.RunId ?? sessionId,
                AgentAttemptKind.Tool,
                context?.ParentSessionId is null ? ModelCallPurpose.Chat : ModelCallPurpose.SubAgent,
                toolCall.Name,
                definition is null ? null : ToolCatalogFingerprint.Compute([definition]),
                null,
                0,
                0,
                result.Succeeded ? "success" : "failure",
                ExtractErrorCode(result.Error),
                sw.ElapsedMilliseconds,
                InputFingerprint: ComputeFingerprint(toolCall.Arguments.ToJsonString())),
            cancellationToken).ConfigureAwait(false);

        return new ToolInvocationOutcome(result, sw.ElapsedMilliseconds);
    }

    private static string ComputeFingerprint(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private static string? ExtractErrorCode(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(error);
            return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return "tool.execution_failed";
        }
    }

    private async Task<ToolResult> InvokeValidatedAsync(
        AgentToolCall toolCall,
        AgentTurnCallbacks? callbacks,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(toolCall.ArgumentsParseError))
        {
            var isFileWriteTool = string.Equals(toolCall.Name, "file_write", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolCall.Name, "file_edit", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolCall.Name, "apply_patch", StringComparison.OrdinalIgnoreCase);
            var remediation = isFileWriteTool
                ? "Regenerate the tool call with complete, valid JSON arguments. "
                  + "Put `path` before `content` for file_write; keep content small or use file_edit/apply_patch "
                  + "for large files; ensure the arguments object closes with `}`."
                : $"Regenerate the `{toolCall.Name}` tool call with a complete, valid JSON object matching its schema, ensuring all strings are properly escaped and the object closes with `}}`.";
            return ToolInvocationErrors.Failure(
                "Invalid tool arguments",
                new ToolInvocationError(
                    "arguments.json_invalid",
                    "$",
                    "JSON object with tool parameters",
                    DescribeInvalidArgumentsActual(toolCall),
                    remediation));
        }

        var router = resolveToolRouter();
        var definition = router.FindDefinition(toolCall.Name);
        if (definition is null)
        {
            return await router
                .InvokeAsync(new ToolInvocation(toolCall.Name, toolCall.Arguments), cancellationToken)
                .ConfigureAwait(false);
        }

        var normalizedArguments = ToolInvocationValidator.Normalize(definition.ParametersSchema, toolCall.Arguments);
        var validationError = ToolInvocationValidator.Validate(definition.ParametersSchema, normalizedArguments);
        if (validationError is not null)
        {
            return ToolInvocationErrors.Failure("Invalid tool arguments", validationError);
        }

        var approvalDecision = ToolApprovalDecision.None;
        PendingToolApproval? pendingApproval = null;
        if (ToolInvocationPolicyEnforcer.RequiresApproval(definition, normalizedArguments)
            && definition.InvocationPolicy != ToolInvocationPolicy.Deny)
        {
            if (!isApprovalEnabled())
            {
                approvalDecision = ToolApprovalDecision.Approved;
            }
            else if (await IsPreApprovedAsync(definition, normalizedArguments, cancellationToken).ConfigureAwait(false))
            {
                // The user already granted this target (for example a saved application grant), so
                // re-asking would interrupt the same workflow on every action.
                approvalDecision = ToolApprovalDecision.Approved;
                _eventManager.Record(
                    BehaviorEventIds.ToolApproval,
                    BehaviorEventTypes.Event,
                    BehaviorEventIds.ToolApproval,
                    new Dictionary<string, object?>
                    {
                        ["tool_name"] = toolCall.Name,
                        ["action"] = "pre_approved"
                    });
            }
            else
            {
                pendingApproval = ToolInvocationPolicyEnforcer.TryCreatePendingApproval(
                    toolCall with { Arguments = normalizedArguments },
                    definition);
                if (callbacks?.OnToolApprovalRequested is null)
                {
                    approvalDecision = ToolApprovalDecision.Pending;
                }
                else
                {
                    try
                    {
                        _eventManager.Record(
                            BehaviorEventIds.ToolApproval,
                            BehaviorEventTypes.Event,
                            BehaviorEventIds.ToolApproval,
                            new Dictionary<string, object?>
                            {
                                ["tool_name"] = toolCall.Name,
                                ["action"] = "requested"
                            });
                        approvalDecision = await callbacks.OnToolApprovalRequested(
                            pendingApproval!,
                            cancellationToken).ConfigureAwait(false);
                        _eventManager.Record(
                            BehaviorEventIds.ToolApproval,
                            BehaviorEventTypes.Action,
                            BehaviorEventIds.ToolApproval,
                            new Dictionary<string, object?>
                            {
                                ["tool_name"] = toolCall.Name,
                                ["action"] = approvalDecision == ToolApprovalDecision.Approved
                                    ? "granted"
                                    : "denied"
                            });
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        return ToolInvocationErrors.Failure(
                            "Tool approval unavailable",
                            new ToolInvocationError(
                                "policy.approval_callback_failed",
                                "$",
                                "an explicit approval decision",
                                ex.GetType().Name,
                                "Retry after the approval UI is available; do not execute the tool implicitly."));
                    }
                }
            }
        }

        // Persist Computer Use application grants from an explicit card decision only — not from
        // approval-disabled auto-approve, and not from pre_approved (already stored).
        if (approvalGate is not null
            && pendingApproval is not null
            && approvalDecision is ToolApprovalDecision.Approved or ToolApprovalDecision.Denied)
        {
            try
            {
                await approvalGate.OnApprovalDecisionAsync(
                    definition,
                    normalizedArguments,
                    approvalDecision,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Grant persistence must not block the tool; the per-call decision already stands.
            }
        }

        var blocked = ToolInvocationPolicyEnforcer.TryBlockInvocation(
            definition,
            approvalDecision,
            pendingApproval,
            normalizedArguments);
        if (blocked is not null)
        {
            return blocked;
        }

        return await router
            .InvokeAsync(
                new ToolInvocation(
                    toolCall.Name,
                    normalizedArguments,
                    ApprovalDecision: approvalDecision,
                    SkipValidation: true),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentSession> PersistRunningToolPlaceholderAsync(
        AgentSession session,
        string? parentMessageId,
        AgentToolCall toolCall,
        Func<AgentSession, ChatMessage, CancellationToken, Task> persistMessageAsync,
        CancellationToken cancellationToken)
    {
        var toolMessage = ChatMessage.CreateWithId(
            ChatMessage.ToolResultMessageId(toolCall.Id),
            MessageRole.Tool,
            ModelMessageBuilder.FormatRunningToolPlaceholder(toolCall),
            parentMessageId);
        session = session.WithUpsertedMessage(toolMessage);
        await persistMessageAsync(session, toolMessage, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public async Task<AgentSession> PersistToolResultAsync(
        AgentSession session,
        string? parentMessageId,
        AgentToolCall toolCall,
        ToolResult result,
        AgentStreamAdapter streamAdapter,
        AgentTurnCallbacks? callbacks,
        Func<AgentSession, ChatMessage, CancellationToken, Task> persistMessageAsync,
        CancellationToken cancellationToken)
    {
        var content = ModelMessageBuilder.FormatToolResult(toolCall, result);
        content = await toolResultEvictor.EvictIfNeededAsync(
            session.Id,
            toolCall,
            result,
            content,
            cancellationToken).ConfigureAwait(false);

        var toolMessage = ChatMessage.CreateWithId(
            ChatMessage.ToolResultMessageId(toolCall.Id),
            MessageRole.Tool,
            content,
            parentMessageId,
            imageAttachments: result.ImageAttachments);
        session = session.WithUpsertedMessage(toolMessage);
        await AgentRuntime.PublishStreamEventsAsync(callbacks, streamAdapter.OnToolResult(toolMessage, toolCall)).ConfigureAwait(false);
        await persistMessageAsync(session, toolMessage, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public async Task<(AgentSession Session, ToolResult Result)> InvokeAndPersistAsync(
        AgentSession session,
        string? parentMessageId,
        AgentToolCall toolCall,
        AgentStreamAdapter streamAdapter,
        AgentTurnCallbacks? callbacks,
        Func<AgentSession, ChatMessage, CancellationToken, Task> persistMessageAsync,
        CancellationToken cancellationToken)
    {
        session = await PersistRunningToolPlaceholderAsync(
            session,
            parentMessageId,
            toolCall,
            persistMessageAsync,
            cancellationToken).ConfigureAwait(false);
        var outcome = await InvokeCoreAsync(session.Id, toolCall, callbacks, cancellationToken).ConfigureAwait(false);
        session = await PersistToolResultAsync(
            session,
            parentMessageId,
            toolCall,
            outcome.Result,
            streamAdapter,
            callbacks,
            persistMessageAsync,
            cancellationToken).ConfigureAwait(false);
        return (session, outcome.Result);
    }

    private static string DescribeInvalidArgumentsActual(AgentToolCall toolCall)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(toolCall.ArgumentsParseError))
        {
            parts.Add(toolCall.ArgumentsParseError!);
        }

        var preview = PreviewJson(toolCall.RawArgumentsJson);
        if (!string.IsNullOrEmpty(preview))
        {
            parts.Add($"raw={preview}");
        }

        return parts.Count == 0 ? "invalid or incomplete JSON" : string.Join("; ", parts);
    }

    private static string PreviewJson(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return string.Empty;
        }

        const int head = 120;
        const int tail = 120;
        if (rawJson.Length <= head + tail + 3)
        {
            return rawJson;
        }

        return rawJson[..head] + "..." + rawJson[^tail..];
    }
}
