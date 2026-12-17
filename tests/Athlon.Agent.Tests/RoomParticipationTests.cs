using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

public sealed class RoomParticipationTests
{
    [Fact]
    public void Decide_OnCall_WithoutMention_IsSilence()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.OnCall,
            RequireMention = true,
            Proactivity = 100
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("这段代码超时了怎么办？")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.Silence, decision.Action);
        Assert.Equal("require_mention", decision.Reason);
    }

    [Fact]
    public void Decide_Mention_TriggersFullAgentTurn()
    {
        var settings = RoomParticipationSettings.CreateDefault();
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("@agent 帮我看下这段报错")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.FullAgentTurn, decision.Action);
        Assert.Equal("mentioned", decision.Reason);
        Assert.True(decision.EnableTools);
        Assert.Contains("帮我看下这段报错", decision.TaskText);
    }

    [Fact]
    public void Decide_EmptyMention_RepliesToPriorContext()
    {
        var settings = RoomParticipationSettings.CreateDefault();
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("@athlon")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.LightReply, decision.Action);
        Assert.Equal("mention_empty", decision.Reason);
        Assert.Equal(RoomReplyStyles.Clarify, decision.ReplyStyle);
        Assert.False(decision.EnableTools);
        Assert.True(string.IsNullOrWhiteSpace(decision.TaskText));
    }

    [Fact]
    public void Decide_Teammate_TechQuestion_CanSpeakWithTools()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 80,
            MinIntervalSeconds = 0
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("这个 API timeout 是怎么回事？")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.FullAgentTurn, decision.Action);
        Assert.True(decision.EnableTools);
        Assert.StartsWith("proactive_score_", decision.Reason);
    }

    [Fact]
    public void Decide_Teammate_TechQuestion_UsesFullAgentTurnEvenAtLowProactivity()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 20,
            MinIntervalSeconds = 0
        };
        // Score: question 40 + tech 40 = 80; threshold at proactivity 20 ≈ 68 → speak.
        // Any tech-flavored proactive turn → FullAgentTurn with tools.
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("这个 API timeout 是怎么回事？")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.FullAgentTurn, decision.Action);
        Assert.True(decision.EnableTools);
    }

    [Fact]
    public void Decide_Teammate_SoftAsk_StaysLightReplyWithoutTools()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 55,
            MinIntervalSeconds = 0
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("这个方案大家觉得可行不")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.LightReply, decision.Action);
        Assert.False(decision.EnableTools);
    }

    [Fact]
    public void LightReplySanitizer_StripsInventedToolCallMarkup()
    {
        const string leaked =
            "我先看一下文件。\n" +
            "<tool_call>\n" +
            "{\"name\":\"file_read\",\"arguments\":{\"path\":\"/tmp/a.txt\"}}\n" +
            "</tool_call>\n" +
            "看起来是超时。";

        var cleaned = RoomLightReplyTextSanitizer.StripLeakedToolCalls(leaked);
        Assert.Contains("我先看一下文件", cleaned, StringComparison.Ordinal);
        Assert.Contains("看起来是超时", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("tool_call", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file_read", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_Teammate_SoftChineseAsk_WithoutQuestionMark_CanSpeak()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 55,
            MinIntervalSeconds = 0
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("这个方案大家觉得可行不")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.NotEqual(RoomParticipationActions.Silence, decision.Action);
        Assert.StartsWith("proactive_score_", decision.Reason);
    }

    [Fact]
    public void Decide_Teammate_DiscussionInvite_CanSpeak()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 60,
            MinIntervalSeconds = 0
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("有没有人一起看下这段日志")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.NotEqual(RoomParticipationActions.Silence, decision.Action);
        Assert.StartsWith("proactive_score_", decision.Reason);
    }

    [Fact]
    public void Decide_Teammate_Greeting_IsSilence()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 100
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("你好")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.Silence, decision.Action);
        Assert.Equal("greeting", decision.Reason);
    }

    [Fact]
    public void Decide_Teammate_RespectsMinInterval()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 100,
            MinIntervalSeconds = 60
        };
        var now = DateTimeOffset.UtcNow;
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("构建报错了，exception 在哪？")],
            lastSpokeAt: now.AddSeconds(-10),
            now: now);

        Assert.Equal(RoomParticipationActions.Silence, decision.Action);
        Assert.Equal("min_interval", decision.Reason);
    }

    [Fact]
    public void Decide_Observer_AlwaysSilent()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Observer,
            Proactivity = 100,
            RequireMention = false
        };
        var decision = RoomParticipationRouter.Decide(
            settings,
            [Human("@agent 请总结一下")],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        // Observer normalize forces requireMention, but mention still... wait, Observer returns early before mention.
        Assert.Equal(RoomParticipationActions.Silence, decision.Action);
        Assert.Equal("observer", decision.Reason);
    }

    [Fact]
    public void Decide_HumanMentionOnly_IsSilence()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            RequireMention = false,
            Proactivity = 100
        };
        var msg = Human("这个 timeout 怎么看？");
        msg.MentionedSenderIds.Add("alice-id");
        var decision = RoomParticipationRouter.Decide(
            settings,
            [msg],
            lastSpokeAt: null,
            now: DateTimeOffset.UtcNow);

        Assert.Equal(RoomParticipationActions.Silence, decision.Action);
        Assert.Equal("human_mention_only", decision.Reason);
    }

    [Fact]
    public void ParticipationStore_PersistsRoundTrip()
    {
        using var temp = new TempDirectoryScope("athlon-room-part");
        var store = new RoomParticipationStore(new TempPathProvider(temp.Root));
        var roomStore = new RoomStore(new TempPathProvider(temp.Root));
        var room = roomStore.CreateRoom();

        var saved = store.Save(room.Id, new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.Teammate,
            Proactivity = 55,
            RequireMention = false,
            DebounceMs = 900,
            MinIntervalSeconds = 15,
            MaxReplyChars = 320,
            AllowHumor = true
        });

        Assert.Equal(RoomParticipationModes.Teammate, saved.Mode);
        Assert.Equal(55, saved.Proactivity);
        Assert.False(saved.RequireMention);

        var fresh = new RoomParticipationStore(new TempPathProvider(temp.Root));
        var loaded = fresh.GetOrCreate(room.Id);
        Assert.Equal(RoomParticipationModes.Teammate, loaded.Mode);
        Assert.Equal(55, loaded.Proactivity);
        Assert.Equal(900, loaded.DebounceMs);
        Assert.True(loaded.AllowHumor);
    }

    [Fact]
    public void Normalize_OnCall_ForcesRequireMention()
    {
        var settings = new RoomParticipationSettings
        {
            Mode = RoomParticipationModes.OnCall,
            RequireMention = false
        };
        RoomParticipationSettings.Normalize(settings);
        Assert.True(settings.RequireMention);
    }

    private static RoomMessage Human(string text) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12],
        SenderId = "human-1",
        DisplayName = "Alice",
        Kind = "text",
        Text = text,
        CreatedAt = DateTimeOffset.UtcNow
    };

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
