namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// Pure range selection for one checkpoint pass: decides which prefix becomes the summary and
/// which suffix is kept verbatim.
///
/// <para>Split out of <c>ConversationCompactor</c> so the decision can be tested without a
/// storage service, a model client, or session state. It delegates every pairing and budget rule
/// to <see cref="CheckpointHistoryBuilder"/> rather than restating them: a second copy of the
/// tool-pairing walk is exactly how a checkpoint ends up orphaning a tool result.</para>
/// </summary>
public static class CompactRangeSelector
{
    /// <summary>One selected range: the summarizable prefix and the verbatim retention.</summary>
    /// <param name="PrefixToSummarize">Messages folded into the summary, in order.</param>
    /// <param name="RetainedUsers">Recent real user messages kept verbatim (all precede the tail).</param>
    /// <param name="PairingTail">Pairing-safe, budgeted suffix of the active turn kept verbatim.</param>
    /// <param name="SummarizedEndExclusive">Index where the tail starts.</param>
    public sealed record CompactRange(
        IReadOnlyList<ChatMessage> PrefixToSummarize,
        IReadOnlyList<ChatMessage> RetainedUsers,
        IReadOnlyList<ChatMessage> PairingTail,
        int SummarizedEndExclusive)
    {
        /// <summary>Every message kept verbatim after the summary, in conversation order.</summary>
        public IReadOnlyList<ChatMessage> RetainedTail
        {
            get
            {
                if (RetainedUsers.Count == 0)
                {
                    return PairingTail;
                }

                if (PairingTail.Count == 0)
                {
                    return RetainedUsers;
                }

                var tail = new List<ChatMessage>(RetainedUsers.Count + PairingTail.Count);
                tail.AddRange(RetainedUsers);
                tail.AddRange(PairingTail);
                return tail;
            }
        }

        /// <summary>True when the selection would replace nothing.</summary>
        public bool IsEmpty => PrefixToSummarize.Count == 0;
    }

    /// <summary>
    /// Select by token budgets: keep recent user turns up to
    /// <paramref name="retainUserTokenBudget"/>, then a pairing-safe tail up to
    /// <paramref name="retainTailTokenBudget"/>.
    /// </summary>
    /// <param name="conversation">Conversation without compaction audits or handoff notes.</param>
    /// <param name="retainUserTokenBudget">Token budget for verbatim user messages.</param>
    /// <param name="maxRetainedUserMessages">Hard cap on retained user messages; <c>&lt;= 0</c> means no cap.</param>
    /// <param name="retainTailTokenBudget">Token budget for the active-turn tail.</param>
    /// <param name="hygiene">Hygiene settings used for message pricing, when available.</param>
    /// <returns>The selected range, or null when nothing would be replaced.</returns>
    public static CompactRange? SelectByBudgets(
        IReadOnlyList<ChatMessage> conversation,
        int retainUserTokenBudget,
        int maxRetainedUserMessages,
        int retainTailTokenBudget,
        RequestHistoryHygieneSettings? hygiene = null)
    {
        var split = CheckpointHistoryBuilder.TrySplit(
            conversation,
            retainUserTokenBudget,
            maxRetainedUserMessages > 0 ? maxRetainedUserMessages : int.MaxValue,
            retainTailTokenBudget,
            hygiene);
        return split is null ? null : FromSplit(split);
    }

    /// <summary>
    /// Select by message count: keep the last <paramref name="keepMessages"/> messages, walked back
    /// so a tool pair is not split. That puts the user turn before an open tool group into the
    /// summarized prefix.
    /// </summary>
    /// <param name="conversation">Conversation without compaction audits or handoff notes.</param>
    /// <param name="estimatedTokens">Current history estimate, used by the static cutoff rules.</param>
    /// <param name="settings">Compaction settings supplying the static trigger thresholds.</param>
    /// <returns>The selected range, or null when the cutoff is at either end.</returns>
    public static CompactRange? SelectByKeepMessages(
        IReadOnlyList<ChatMessage> conversation,
        int estimatedTokens,
        ContextCompactionSettings settings)
    {
        var cutoff = ConversationCutoffPlanner.DetermineCutoffIndex(conversation, estimatedTokens, settings);
        if (cutoff <= 0 || cutoff >= conversation.Count)
        {
            return null;
        }

        return new CompactRange(
            conversation.Take(cutoff).ToList(),
            Array.Empty<ChatMessage>(),
            conversation.Skip(cutoff).ToList(),
            cutoff);
    }

    /// <summary>
    /// Select the whole conversation with nothing kept verbatim. Used when a session handoff note
    /// already carries the task skeleton, and as a manual-compact fallback when
    /// <see cref="SelectByBudgets"/> finds nothing to replace.
    /// </summary>
    /// <param name="conversation">Conversation without compaction audits or handoff notes.</param>
    /// <param name="requirePairingBalance">
    /// When true (default), return null while a tool call is still open. A handoff-backed compact
    /// passes false so an oversized active turn can still be fully replaced by summary + note.
    /// </param>
    /// <returns>The whole-conversation range, or null when empty or pairing-imbalanced.</returns>
    public static CompactRange? SelectAll(
        IReadOnlyList<ChatMessage> conversation,
        bool requirePairingBalance = true)
    {
        var split = CheckpointHistoryBuilder.SummarizeAll(conversation, requirePairingBalance);
        return split is null ? null : FromSplit(split);
    }

    /// <summary>
    /// True when every message the summary would replace is itself an earlier checkpoint, so
    /// compacting again would only re-summarize a summary.
    /// </summary>
    /// <param name="range">Selection to inspect.</param>
    /// <returns>True when the prefix holds nothing but earlier checkpoints.</returns>
    public static bool OnlyReplacesCheckpoints(CompactRange range)
    {
        var kept = range.RetainedUsers.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
        return range.PrefixToSummarize
            .Where(message => !kept.Contains(message.Id))
            .All(message => SummaryMessageBuilder.IsSummaryMessage(message)
                || SessionHandoffNote.IsHandoffMessage(message));
    }

    private static CompactRange FromSplit(CheckpointHistoryBuilder.CheckpointSplit split) =>
        new(
            split.PrefixToSummarize,
            split.RetainedUsers,
            split.PairingTail,
            split.SummarizedEndExclusive);
}
