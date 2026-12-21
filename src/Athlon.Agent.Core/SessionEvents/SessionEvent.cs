namespace Athlon.Agent.Core.SessionEvents;

/// <summary>Kind of append-only session log entry.</summary>
public enum SessionEventKind
{
    /// <summary>A message-producing event that enters both human track and (initially) model surface.</summary>
    MessageAppend = 0,

    /// <summary>Replaces a span of the current model surface with <see cref="SessionEvent.Message"/> (usually Summary).</summary>
    SurfaceReplace = 1,

    /// <summary>Clears the model surface (and marks human track as cleared for new empty session UX).</summary>
    SurfaceClear = 2,

    /// <summary>Removes one user turn from both model surface and human track (intentional erase).</summary>
    SurfaceDeleteTurn = 3
}

/// <summary>
/// DSH-style surface operation. <see cref="StartSeq"/> / <see cref="EndSeq"/> are inclusive event
/// sequence numbers of nodes currently on the model surface.
/// </summary>
public sealed record SurfaceOp(
    string Op,
    long StartSeq,
    long EndSeq)
{
    public const string Replace = "replace";

    public static SurfaceOp CreateReplace(long startSeq, long endSeq) =>
        new(Replace, startSeq, endSeq);
}

/// <summary>One append-only row in <c>events.jsonl</c>.</summary>
public sealed record SessionEvent(
    long Seq,
    string Id,
    SessionEventKind Kind,
    DateTimeOffset At,
    ChatMessage? Message = null,
    SurfaceOp? SurfaceOp = null,
    IReadOnlyList<long>? SourceEventSeqs = null,
    IReadOnlyList<string>? ShadowedMessageIds = null,
    string? DeletedUserMessageId = null)
{
    public static SessionEvent MessageAppend(long seq, ChatMessage message) =>
        new(
            Seq: seq,
            Id: IdGen.NewId(),
            Kind: SessionEventKind.MessageAppend,
            At: DateTimeOffset.UtcNow,
            Message: message);

    public static SessionEvent SurfaceReplace(
        long seq,
        ChatMessage summaryMessage,
        SurfaceOp surfaceOp,
        IReadOnlyList<long> sourceEventSeqs,
        IReadOnlyList<string> shadowedMessageIds) =>
        new(
            Seq: seq,
            Id: IdGen.NewId(),
            Kind: SessionEventKind.SurfaceReplace,
            At: DateTimeOffset.UtcNow,
            Message: summaryMessage,
            SurfaceOp: surfaceOp,
            SourceEventSeqs: sourceEventSeqs,
            ShadowedMessageIds: shadowedMessageIds);

    public static SessionEvent SurfaceClear(long seq) =>
        new(seq, IdGen.NewId(), SessionEventKind.SurfaceClear, DateTimeOffset.UtcNow);

    public static SessionEvent SurfaceDeleteTurn(long seq, string userMessageId) =>
        new(
            Seq: seq,
            Id: IdGen.NewId(),
            Kind: SessionEventKind.SurfaceDeleteTurn,
            At: DateTimeOffset.UtcNow,
            DeletedUserMessageId: userMessageId);
}
