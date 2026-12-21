namespace Athlon.Agent.Core.Compaction;

public readonly record struct HandoffNoteAppendResult(bool Written, int CurrentChars, int MaxChars)
{
    public int RemainingChars => Math.Max(0, MaxChars - CurrentChars);
}

public static class SessionHandoffNote
{
    public const string Marker = "[session-handoff]";

    public const int MaxChars = 16_000;

    public static ChatMessage CreateMessage(string note) =>
        ChatMessage.Create(MessageRole.User, Marker + "\n" + note.Trim());

    /// <summary>
    /// Stable id so repeated checkpoints replace the previous handoff node instead of stacking
    /// User-role notes into the model surface.
    /// </summary>
    public static ChatMessage CreateMessage(string note, string sessionId) =>
        ChatMessage.CreateWithId(
            "handoff:" + sessionId,
            MessageRole.User,
            Marker + "\n" + note.Trim());

    public static bool IsHandoffMessage(ChatMessage message) =>
        message.Role == MessageRole.User
        && message.Content.StartsWith(Marker, StringComparison.Ordinal);
}
