using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Infrastructure;

/// <summary>Summary request and handoff reload.</summary>
public sealed partial class ConversationCompactor
{
    /// <summary>
    /// Ensures an event log exists, then appends a SurfaceReplace for this checkpoint.
    /// Required for cutover: compaction without a durable replace is not committed.
    /// </summary>
    private async Task RecordReplaceEventAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> preCompactMessages,
        ChatMessage summaryMessage,
        IReadOnlyList<ChatMessage> shadowed,
        CancellationToken cancellationToken)
    {
        if (shadowed.Count == 0)
        {
            throw new InvalidOperationException("Cannot record a surface replace with an empty shadowed span.");
        }

        var existing = await _eventStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (existing.Count == 0)
        {
            var synthesized = SessionEventSynthesizer.FromMessages(preCompactMessages);
            if (synthesized.Count > 0)
            {
                await _eventStore.AppendManyAsync(sessionId, synthesized, cancellationToken)
                    .ConfigureAwait(false);
                existing = synthesized;
            }
        }
        else
        {
            // Tests and legacy caches can grow AgentSession.Messages without committing the
            // new nodes. Append only ids the log has never seen so a later replace can shadow them.
            var knownIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var evt in existing)
            {
                if (evt.Message is { } logged)
                {
                    knownIds.Add(logged.Id);
                }

                if (evt.ShadowedMessageIds is { Count: > 0 } previouslyShadowedIds)
                {
                    foreach (var id in previouslyShadowedIds)
                    {
                        knownIds.Add(id);
                    }
                }
            }

            var missing = preCompactMessages
                .Where(message => message.Role != MessageRole.Compaction && knownIds.Add(message.Id))
                .ToList();
            if (missing.Count > 0)
            {
                var appendSeq = await _eventStore.PeekNextSeqAsync(sessionId, cancellationToken)
                    .ConfigureAwait(false);
                var appended = new List<SessionEvent>(missing.Count);
                foreach (var message in missing)
                {
                    appended.Add(SessionEvent.MessageAppend(appendSeq++, message));
                }

                await _eventStore.AppendManyAsync(sessionId, appended, cancellationToken)
                    .ConfigureAwait(false);
                existing = await _eventStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
            }
        }

        var sourceSeqs = new List<long>(shadowed.Count);
        var shadowedIds = new List<string>(shadowed.Count);
        foreach (var message in shadowed)
        {
            shadowedIds.Add(message.Id);
            var seq = SurfaceProjector.FindModelSurfaceSeq(existing, message.Id);
            if (seq is { } found)
            {
                sourceSeqs.Add(found);
            }
        }

        if (sourceSeqs.Count == 0)
        {
            throw new InvalidOperationException(
                "Cannot record a surface replace: none of the shadowed messages are on the model surface.");
        }

        var nextSeq = await _eventStore.PeekNextSeqAsync(sessionId, cancellationToken)
            .ConfigureAwait(false);
        var replace = SessionEvent.SurfaceReplace(
            nextSeq,
            summaryMessage,
            SurfaceOp.CreateReplace(sourceSeqs.Min(), sourceSeqs.Max()),
            sourceSeqs,
            shadowedIds);
        await _eventStore.AppendAsync(sessionId, replace, cancellationToken).ConfigureAwait(false);
    }

    private async Task AppendModelMessageEventAsync(
        string sessionId,
        ChatMessage message,
        CancellationToken cancellationToken)
    {
        var events = await _eventStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var existingSeq = SurfaceProjector.FindModelSurfaceSeq(events, message.Id);
        var nextSeq = await _eventStore.PeekNextSeqAsync(sessionId, cancellationToken)
            .ConfigureAwait(false);
        if (existingSeq is { } seq)
        {
            await _eventStore.AppendAsync(
                    sessionId,
                    SessionEvent.SurfaceReplace(
                        nextSeq,
                        message,
                        SurfaceOp.CreateReplace(seq, seq),
                        [seq],
                        [message.Id]),
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await _eventStore.AppendAsync(
                sessionId,
                SessionEvent.MessageAppend(nextSeq, message),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ChatMessage?> LoadHandoffMessageAsync(string sessionId, CancellationToken cancellationToken)
    {
        var note = await storage.ReadHandoffNoteAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(note)
            ? null
            : SessionHandoffNote.CreateMessage(note, sessionId);
    }

    /// <summary>
    /// Persists which messages the checkpoint replaced. Best effort: the store is an audit side
    /// channel, so a failure here must not turn a committed checkpoint into a failed turn.
    /// </summary>
    private async Task RecordSurfaceAsync(
        string sessionId,
        ChatMessage summaryMessage,
        IReadOnlyList<ChatMessage> shadowed,
        IReadOnlyList<ChatMessage> retained,
        int tokensBefore,
        int tokensAfter,
        CompactionExecutionRequest request,
        CancellationToken cancellationToken)
    {
        if (_surfaceStore is null || shadowed.Count == 0)
        {
            return;
        }

        try
        {
            await _surfaceStore.AppendAsync(
                sessionId,
                new CompactionSurfaceRecord(
                    CompactionId: IdGen.NewId(),
                    SummaryMessageId: summaryMessage.Id,
                    ShadowedMessageIds: shadowed.Select(message => message.Id).ToList(),
                    RetainedMessageIds: retained.Select(message => message.Id).ToList(),
                    TokensBefore: tokensBefore,
                    TokensAfter: tokensAfter,
                    RecordedAt: DateTimeOffset.UtcNow,
                    Trigger: request.Force ? "force" : "pressure",
                    Strategy: request.Strategy.ToString()),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning(
                "Failed to record compaction surface for session {SessionId}: {Message}",
                sessionId,
                ex.Message);
        }
    }

    private static int EstimateCompactedTokens(
        ChatMessage summaryMessage,
        IReadOnlyList<ChatMessage> retainedTail,
        ContextCompactionSettings cfg,
        ChatMessage? handoffMessage = null)
    {
        var messages = new List<ChatMessage>(retainedTail.Count + 2) { summaryMessage };
        if (handoffMessage is not null)
        {
            messages.Add(handoffMessage);
        }

        messages.AddRange(retainedTail);
        return ContextTokenEstimator.Estimate(
            messages,
            cfg.IncludeReasoningInModelContext,
            hygiene: cfg.RequestHistoryHygiene);
    }

    private static AgentModelRequest BuildSummaryRequest(
        IReadOnlyList<ChatMessage> prefix,
        ContextCompactionSettings cfg,
        CompactionExecutionRequest request,
        string? mustPreserve,
        bool computeAuditMetrics,
        bool handoffNotePresent,
        out int? summaryInputCharsBefore,
        out int? summaryInputCharsAfter,
        out int? hygieneSavingsEstimate)
    {
        var pressure = request.Plan?.Pressure;
        var effectiveMaxChars = ResolveSummaryMaxChars(cfg, pressure, request.Force);
        var effectiveMaxTokens = ResolveSummaryMaxTokens(cfg, pressure, request.Force);
        var hygieneSettings = ResolveSummaryHygieneSettings(cfg, pressure, request.Force);
        var runtime = request.RuntimeContext;
        var environmentPrompt = runtime?.EnvironmentPrompt ?? string.Empty;
        var calibrationMultiplier = runtime?.CalibrationMultiplier ?? 1.0;

        summaryInputCharsBefore = null;
        summaryInputCharsAfter = null;
        hygieneSavingsEstimate = null;

        var fitted = SummaryInputFitter.Fit(
            SummaryToolTrace.Apply(prefix),
            ResolveSummaryInputMaxTokens(cfg, runtime?.Budget, effectiveMaxChars, effectiveMaxTokens),
            cfg,
            calibrationMultiplier);
        var summaryInput = fitted.Messages;

        if (computeAuditMetrics)
        {
            var formatted = ConversationSummaryFormatter.FormatMessages(summaryInput);
            summaryInputCharsBefore = formatted.Length;
            summaryInputCharsAfter = formatted.Length;

            if (formatted.Length > effectiveMaxChars
                || ContextTokenEstimator.EstimateTextTokens(formatted, calibrationMultiplier) > hygieneSettings.MaxToolResultTokens)
            {
                var compacted = RequestHistoryHygiene.CompactTextForSummary(formatted, hygieneSettings);
                formatted = compacted.Text;
                summaryInputCharsBefore = compacted.CharsBefore;
                summaryInputCharsAfter = compacted.CharsAfter;
                hygieneSavingsEstimate = compacted.EstimatedSavingsTokens;
            }

            if (formatted.Length > effectiveMaxChars)
            {
                formatted = ConversationSummaryFormatter.FitToMaxChars(formatted, effectiveMaxChars);
                summaryInputCharsAfter = formatted.Length;
            }
        }

        var built = ModelMessagesForApiBuilder.Build(
            cache: null,
            environmentPrompt,
            summaryInput,
            cfg);
        var hygieneResult = RequestHistoryHygiene.ApplyToModelMessages(built.Messages, hygieneSettings);
        var messages = hygieneResult.Messages.ToList();
        hygieneSavingsEstimate = Math.Max(
            hygieneSavingsEstimate ?? 0,
            built.EstimatedSavingsTokens + hygieneResult.EstimatedSavingsTokens);

        messages.Add(new AgentModelMessage(
            "user",
            BuildSummaryPrompt(
                ConversationCompactionDefaults.DefaultSummaryPrompt,
                ConversationCompactionDefaults.PrecedingMessagesPlaceholder,
                mustPreserve,
                handoffNotePresent,
                summaryInput.Any(SummaryMessageBuilder.IsSummaryMessage))));

        return new AgentModelRequest(
            messages,
            Array.Empty<ToolDefinition>(),
            AllowToolCalls: false,
            MaxTokens: effectiveMaxTokens);
    }

    /// <summary>
    /// Input cap for the summary request: the configured character limit, and never more than the
    /// window minus the summary output, system prompt, margin and the summary instructions.
    /// </summary>
    private static int ResolveSummaryInputMaxTokens(
        ContextCompactionSettings cfg,
        ContextBudgetSnapshot? budget,
        int maxChars,
        int maxOutputTokens)
    {
        const int summaryInstructionsTokens = 1_024;
        var window = budget?.TotalWindow ?? Math.Max(1, cfg.ContextWindowTokens);
        var systemTokens = budget?.SystemTokens ?? 0;
        var marginTokens = budget?.MarginTokens ?? (int)Math.Floor(window * cfg.DynamicCompaction.SafetyMarginRatio);
        var fromWindow = window - maxOutputTokens - systemTokens - marginTokens - summaryInstructionsTokens;
        var fromChars = ContextTokenEstimator.EstimateTokensForCharacters(maxChars);
        return Math.Max(1_024, Math.Min(fromChars, fromWindow));
    }

    private static int ResolveSummaryMaxTokens(
        ContextCompactionSettings cfg,
        ContextPressureLevel? pressure,
        bool force) =>
        force || pressure == ContextPressureLevel.Overflow
            ? Math.Max(128, Math.Min(cfg.SummaryMaxTokens, cfg.SummaryMaxTokens / 2))
            : cfg.SummaryMaxTokens;

    private static int ResolveSummaryMaxChars(
        ContextCompactionSettings cfg,
        ContextPressureLevel? pressure,
        bool force) =>
        force || pressure == ContextPressureLevel.Overflow
            ? Math.Max(1024, Math.Min(cfg.MaxConversationCharsForSummary, cfg.MaxConversationCharsForSummary / 4))
            : cfg.MaxConversationCharsForSummary;

    private static RequestHistoryHygieneSettings ResolveSummaryHygieneSettings(
        ContextCompactionSettings cfg,
        ContextPressureLevel? pressure,
        bool force)
    {
        if (!force && pressure != ContextPressureLevel.Overflow)
        {
            return cfg.RequestHistoryHygiene;
        }

        return new RequestHistoryHygieneSettings
        {
            Enabled = cfg.RequestHistoryHygiene.Enabled,
            MaxToolResultLines = Math.Max(16, Math.Min(cfg.RequestHistoryHygiene.MaxToolResultLines, cfg.RequestHistoryHygiene.MaxToolResultLines / 2)),
            MaxToolResultBytes = Math.Max(1024, Math.Min(cfg.RequestHistoryHygiene.MaxToolResultBytes, cfg.RequestHistoryHygiene.MaxToolResultBytes / 2)),
            MaxToolResultTokens = Math.Max(256, Math.Min(cfg.RequestHistoryHygiene.MaxToolResultTokens, cfg.RequestHistoryHygiene.MaxToolResultTokens / 2)),
            MaxToolArgumentStringBytes = Math.Max(256, Math.Min(cfg.RequestHistoryHygiene.MaxToolArgumentStringBytes, cfg.RequestHistoryHygiene.MaxToolArgumentStringBytes / 2)),
            MaxToolArgumentStringTokens = Math.Max(64, Math.Min(cfg.RequestHistoryHygiene.MaxToolArgumentStringTokens, cfg.RequestHistoryHygiene.MaxToolArgumentStringTokens / 2)),
            MaxArrayItems = cfg.RequestHistoryHygiene.MaxArrayItems
        };
    }

    private static string BuildSummaryPrompt(
        string template,
        string formattedMessages,
        string? mustPreserveAppendix,
        bool handoffNotePresent,
        bool previousCheckpointPresent = false)
    {
        var mustPreserve = string.IsNullOrWhiteSpace(mustPreserveAppendix) ? string.Empty : mustPreserveAppendix.Trim();
        var prompt = template
            .Replace("{must_preserve}", mustPreserve, StringComparison.Ordinal)
            .Replace("{messages}", formattedMessages, StringComparison.Ordinal);
        if (previousCheckpointPresent)
        {
            prompt += "\n\n" + ConversationCompactionDefaults.PreviousCheckpointMergeInstruction;
        }

        if (!handoffNotePresent)
        {
            return prompt;
        }

        return prompt + "\n\n" + ConversationCompactionDefaults.HandoffPreservedSummaryOverride;
    }
}
