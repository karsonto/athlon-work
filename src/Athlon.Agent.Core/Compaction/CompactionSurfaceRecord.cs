namespace Athlon.Agent.Core.Compaction;

/// <summary>
/// One recorded surface replacement: a summary message standing in for a span of earlier messages.
///
/// <para>Compaction replaces <c>AgentSession.Messages</c> in place, so after a checkpoint the session
/// no longer says what it used to contain. Persisting that relationship gives three things back:
/// audit (which messages a summary swallowed), recovery (fetch the originals by id), and
/// diagnostics (did this checkpoint actually free anything).</para>
///
/// <para>Ids are recorded rather than positional ranges because <see cref="ChatMessage.Id"/> is the
/// only stable coordinate Athlon has — the message list is re-indexed on every rewrite.</para>
/// </summary>
/// <param name="CompactionId">Identifier of this checkpoint pass.</param>
/// <param name="SummaryMessageId">Id of the summary placeholder that replaced the span.</param>
/// <param name="ShadowedMessageIds">Ids of the messages folded into the summary, in original order.</param>
/// <param name="RetainedMessageIds">Ids kept verbatim after the summary, for exact reconstruction.</param>
/// <param name="TokensBefore">Estimated tokens of the summarized span.</param>
/// <param name="TokensAfter">Estimated tokens of the summary plus the retained tail.</param>
/// <param name="RecordedAt">When the checkpoint committed.</param>
/// <param name="Trigger">Optional trigger label (pressure, force, manual, context-overflow).</param>
/// <param name="Strategy">Compaction strategy that produced this record.</param>
public sealed record CompactionSurfaceRecord(
    string CompactionId,
    string SummaryMessageId,
    IReadOnlyList<string> ShadowedMessageIds,
    IReadOnlyList<string> RetainedMessageIds,
    int TokensBefore,
    int TokensAfter,
    DateTimeOffset RecordedAt,
    string? Trigger = null,
    string? Strategy = null)
{
    /// <summary>Tokens freed by this checkpoint; never negative.</summary>
    public int SavedTokens => Math.Max(0, TokensBefore - TokensAfter);

    /// <summary>True when this record replaced nothing and should not have been written.</summary>
    public bool IsEmpty => ShadowedMessageIds.Count == 0;
}

/// <summary>
/// Persists <see cref="CompactionSurfaceRecord"/> entries for a session.
///
/// <para>Deliberately separate from <c>IFileStorageService</c>: the session and display stores must
/// keep working when this side channel is absent (older sessions, trimmed directories), and a
/// failure to record a checkpoint must never fail the checkpoint itself.</para>
/// </summary>
public interface ICompactionSurfaceStore
{
    /// <summary>Appends one record. Callers should treat failures as non-fatal.</summary>
    Task AppendAsync(
        string sessionId,
        CompactionSurfaceRecord record,
        CancellationToken cancellationToken = default);

    /// <summary>All records for the session, oldest first; empty when none were written.</summary>
    Task<IReadOnlyList<CompactionSurfaceRecord>> LoadAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every message id ever shadowed by a checkpoint in this session. Used to answer "was this
    /// message compacted away" without replaying every record.
    /// </summary>
    Task<IReadOnlySet<string>> LoadShadowedIdsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
}
