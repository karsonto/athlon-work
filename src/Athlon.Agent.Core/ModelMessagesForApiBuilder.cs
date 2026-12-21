using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Core;

public static class ModelMessagesForApiBuilder
{
    public static RequestHistoryHygiene.ApplyResult Build(
        ModelMessageCache? cache,
        string environmentPrompt,
        IReadOnlyList<ChatMessage> history,
        ContextCompactionSettings compaction,
        string? runtimeContext = null,
        RuntimeContextInjectionState? runtimeContextState = null,
        string? tokenBudgetNotice = null,
        string? completionNudge = null)
    {
        var stripUiTrees = compaction.RequestHistoryHygiene.PruneHistoricalUiTree;
        List<AgentModelMessage> messages;
        if (cache is not null)
        {
            messages = cache.Build(
                environmentPrompt,
                history,
                compaction.IncludeReasoningInModelContext,
                stripUiTrees);
        }
        else
        {
            messages = ModelMessageBuilder.BuildForSession(
                environmentPrompt,
                history,
                compaction.IncludeReasoningInModelContext,
                stripUiTrees);
        }

        var hygieneResult = cache is not null
            ? cache.ApplyHygiene(compaction.RequestHistoryHygiene)
            : RequestHistoryHygiene.ApplyToModelMessages(messages, compaction.RequestHistoryHygiene);

        RequestHistoryHygiene.ApplyResult result;
        if (runtimeContextState is null)
        {
            if (string.IsNullOrWhiteSpace(runtimeContext))
            {
                result = hygieneResult;
            }
            else
            {
                var withContext = hygieneResult.Messages.ToList();
                withContext.Add(new AgentModelMessage("user", runtimeContext));
                result = new RequestHistoryHygiene.ApplyResult(withContext, hygieneResult.EstimatedSavingsTokens);
            }
        }
        else
        {
            var injection = runtimeContextState.SelectForInjection(runtimeContext);
            if (injection.Messages.Count == 0)
            {
                result = hygieneResult;
            }
            else
            {
                var messagesWithRuntimeContext = hygieneResult.Messages.ToList();
                messagesWithRuntimeContext.AddRange(injection.Messages);
                result = new RequestHistoryHygiene.ApplyResult(
                    messagesWithRuntimeContext,
                    hygieneResult.EstimatedSavingsTokens);
            }
        }

        var withMedia = result.Messages.ToList();
        // History build attaches screenshots beside their tool result so a direct model-message
        // build stays provider-compatible. The API payload keeps that prefix byte-stable and
        // re-appends only the newest shots after runtime context.
        ModelMessageBuilder.RemoveInlineToolScreenshots(withMedia);
        ModelMessageBuilder.AppendRetainedToolMedia(
            withMedia,
            history,
            compaction.MaxToolScreenshotsInModelContext,
            stripUiTrees,
            compaction.RequestHistoryHygiene.HistoryUiTreeRetention);
        // Screenshots are user messages and end the tool block; repair any orphan tool rows that
        // survived history reshape so the provider does not 400 on unpaired role=tool.
        withMedia = ModelMessageBuilder.EnsureToolResultsFollowToolCalls(withMedia);
        result = new RequestHistoryHygiene.ApplyResult(withMedia, result.EstimatedSavingsTokens);

        if (string.IsNullOrWhiteSpace(tokenBudgetNotice) && string.IsNullOrWhiteSpace(completionNudge))
        {
            return result;
        }

        var withNotice = result.Messages.ToList();
        if (!string.IsNullOrWhiteSpace(tokenBudgetNotice))
        {
            withNotice.Add(new AgentModelMessage("user", tokenBudgetNotice));
        }

        if (!string.IsNullOrWhiteSpace(completionNudge))
        {
            withNotice.Add(new AgentModelMessage("user", completionNudge));
        }

        return new RequestHistoryHygiene.ApplyResult(withNotice, result.EstimatedSavingsTokens);
    }
}

public sealed class RuntimeContextInjectionState
{
    private string? _lastFingerprint;
    private string? _previousContext;

    public string? LastSelectedContext { get; private set; }

    public bool FingerprintChanged { get; private set; }

    public RuntimeContextInjection SelectForInjection(string? runtimeContext)
    {
        var fingerprint = RuntimeContextSnapshot.ComputeFingerprint(runtimeContext);
        FingerprintChanged = !string.Equals(_lastFingerprint, fingerprint, StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(runtimeContext))
        {
            _lastFingerprint = fingerprint;
            LastSelectedContext = null;
            _previousContext = null;
            return RuntimeContextInjection.Empty;
        }

        List<AgentModelMessage> messages;
        if (FingerprintChanged && !string.IsNullOrWhiteSpace(_previousContext))
        {
            messages =
            [
                new AgentModelMessage("user", "Runtime context updated."),
                new AgentModelMessage("user", runtimeContext)
            ];
        }
        else
        {
            messages = [new AgentModelMessage("user", runtimeContext)];
        }

        _previousContext = runtimeContext;
        _lastFingerprint = fingerprint;
        LastSelectedContext = runtimeContext;
        return new RuntimeContextInjection(messages);
    }
}

public sealed record RuntimeContextInjection(IReadOnlyList<AgentModelMessage> Messages)
{
    public static RuntimeContextInjection Empty { get; } = new([]);
}
