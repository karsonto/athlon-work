namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Normalizes an append so concurrent writers cannot persist two model-surface rows
/// with the same message id, or two events with the same seq.
/// </summary>
public static class SessionEventLog
{
    public static SessionEvent PrepareAppend(IReadOnlyList<SessionEvent> existing, SessionEvent incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);

        var nextSeq = existing.Count == 0 ? 1L : existing.Max(static evt => evt.Seq) + 1;
        if (incoming.Kind == SessionEventKind.MessageAppend
            && incoming.Message is { } message
            && message.Role != MessageRole.Compaction)
        {
            var existingSeq = SurfaceProjector.FindModelSurfaceSeq(existing, message.Id);
            if (existingSeq is { } seq)
            {
                return SessionEvent.SurfaceReplace(
                    nextSeq,
                    message,
                    SurfaceOp.CreateReplace(seq, seq),
                    [seq],
                    [message.Id]);
            }
        }

        return incoming.Seq == nextSeq ? incoming : incoming with { Seq = nextSeq };
    }
}
