using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

public sealed class RoomPhase2Tests
{
    [Fact]
    public void MentionResolver_FindsLongestDisplayName()
    {
        var ids = RoomMentionResolver.Resolve(
            "请 @Alice 和 @Bob 看一下",
            [
                ("a1", "Alice"),
                ("b1", "Bob"),
                ("x1", "Al")
            ]);

        Assert.Contains("a1", ids);
        Assert.Contains("b1", ids);
        Assert.DoesNotContain("x1", ids);
    }

    [Fact]
    public void MentionResolver_IgnoresAgentId()
    {
        var ids = RoomMentionResolver.Resolve(
            "@Athlon 帮忙",
            [(RoomAgentIds.SenderId, "Lingshu"), ("h1", "Alice")]);
        Assert.Empty(ids);
    }

    [Fact]
    public void MemoryStore_PersistsTopicAndPromptBlock()
    {
        using var temp = new TempDirectoryScope("athlon-room-mem");
        var paths = new TempPathProvider(temp.Root);
        var rooms = new RoomStore(paths);
        var room = rooms.CreateRoom();
        var store = new RoomMemoryStore(paths);

        store.TouchMember(room.Id, "h1", "Alice");
        store.ApplyHeuristicTopicUpdate(
            room.Id,
            "这个 API timeout 怎么回事？",
            "先查网关再查下游。",
            "msg1",
            isSummarize: true);

        var loaded = new RoomMemoryStore(paths).GetOrCreate(room.Id);
        Assert.False(string.IsNullOrWhiteSpace(loaded.Topic.Title));
        Assert.Contains("先查网关", loaded.Topic.LastConsensus);
        Assert.Contains(loaded.Members, m => m.SenderId == "h1" && m.DisplayName == "Alice");

        var prompt = RoomMemoryStore.FormatForPrompt(loaded);
        Assert.Contains("Room memory:", prompt);
        Assert.Contains("Topic:", prompt);
    }

    [Fact]
    public void MemoryStore_Clear_ResetsTopic()
    {
        using var temp = new TempDirectoryScope("athlon-room-mem-clear");
        var paths = new TempPathProvider(temp.Root);
        var room = new RoomStore(paths).CreateRoom();
        var store = new RoomMemoryStore(paths);
        store.ApplyHeuristicTopicUpdate(room.Id, "议题A", "共识", "m1", isSummarize: true);
        store.Clear(room.Id);
        var loaded = store.GetOrCreate(room.Id);
        Assert.True(string.IsNullOrWhiteSpace(loaded.Topic.Title));
        Assert.True(string.IsNullOrWhiteSpace(loaded.Topic.LastConsensus));
    }

    [Fact]
    public void ParticipationNormalize_NonFacilitator_ClearsIdleMinutes()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            AutoSummarizeOnIdleMinutes = 10,
            RequireMention = false
        };
        RoomParticipationSettings.Normalize(settings);
        Assert.Equal(0, settings.AutoSummarizeOnIdleMinutes);
    }

    [Fact]
    public void ParticipationNormalize_Facilitator_KeepsIdleMinutes()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Facilitator,
            AutoSummarizeOnIdleMinutes = 10,
            IdleSummarizeMinMessages = 3,
            RequireMention = false
        };
        RoomParticipationSettings.Normalize(settings);
        Assert.Equal(10, settings.AutoSummarizeOnIdleMinutes);
        Assert.Equal(3, settings.IdleSummarizeMinMessages);
    }

    [Fact]
    public void RoomStore_UpdateMessageContent_PersistsMentions()
    {
        using var temp = new TempDirectoryScope("athlon-room-mentions");
        var store = new RoomStore(new TempPathProvider(temp.Root));
        var room = store.CreateRoom();
        var msg = store.AppendMessage(room.Id, new RoomMessage
        {
            SenderId = RoomAgentIds.SenderId,
            DisplayName = RoomAgentIds.DisplayName,
            Kind = "agent",
            Text = "…"
        });

        var updated = store.UpdateMessageContent(room.Id, msg.Id, "@Alice 请看日志", ["alice-1"]);
        Assert.NotNull(updated);
        Assert.Equal("@Alice 请看日志", updated!.Text);
        Assert.Contains("alice-1", updated.MentionedSenderIds);

        var reloaded = store.GetMessages(room.Id).Single(m => m.Id == msg.Id);
        Assert.Contains("alice-1", reloaded.MentionedSenderIds);
    }

    private sealed class TempPathProvider(string root) : IAppPathProvider
    {
        public string RootPath { get; } = root;
        public string ConfigPath => Path.Combine(RootPath, "config");
        public string SessionsPath => Path.Combine(RootPath, "sessions");
        public string AuditPath => Path.Combine(RootPath, "audit");
        public string LogsPath => Path.Combine(RootPath, "logs");
        public string CredentialsPath => Path.Combine(RootPath, "credentials");
        public string SkillsPath => Path.Combine(RootPath, "skills");

        public void EnsureCreated() => Directory.CreateDirectory(RootPath);

        public string ResolveSkillPath(string path) => path;
    }
}
