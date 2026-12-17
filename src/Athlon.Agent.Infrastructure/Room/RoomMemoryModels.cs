namespace Athlon.Agent.Infrastructure.Room;

public sealed class RoomTopicState
{
    public string Title { get; set; } = "";

    public List<string> OpenQuestions { get; set; } = new();

    public string LastConsensus { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string? SourceMessageId { get; set; }
}

public sealed class RoomMemberCard
{
    public string SenderId { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string? PreferredLanguage { get; set; }

    /// <summary>Short free-form note (capped on write).</summary>
    public string RecentNotes { get; set; } = "";

    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RoomMemorySnapshot
{
    public int Version { get; set; } = 1;

    public RoomTopicState Topic { get; set; } = new();

    public List<RoomMemberCard> Members { get; set; } = new();
}
