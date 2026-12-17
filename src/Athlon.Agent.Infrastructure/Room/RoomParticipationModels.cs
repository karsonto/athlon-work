namespace Athlon.Agent.Infrastructure.Room;

public static class RoomParticipationModes
{
    public const string OnCall = "on_call";
    public const string Teammate = "teammate";
    public const string Facilitator = "facilitator";
    public const string Observer = "observer";

    public static string Normalize(string? mode)
    {
        var trimmed = mode?.Trim();
        if (string.Equals(trimmed, Teammate, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "teammate", StringComparison.OrdinalIgnoreCase))
        {
            return Teammate;
        }

        if (string.Equals(trimmed, Facilitator, StringComparison.OrdinalIgnoreCase))
        {
            return Facilitator;
        }

        if (string.Equals(trimmed, Observer, StringComparison.OrdinalIgnoreCase))
        {
            return Observer;
        }

        if (string.Equals(trimmed, "oncall", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, OnCall, StringComparison.OrdinalIgnoreCase))
        {
            return OnCall;
        }

        return OnCall;
    }
}

public static class RoomParticipationActions
{
    public const string Silence = "silence";
    public const string LightReply = "light_reply";
    public const string FullAgentTurn = "full_agent_turn";
}

public static class RoomReplyStyles
{
    public const string ShortChat = "short_chat";
    public const string Clarify = "clarify";
    public const string Summarize = "summarize";
    public const string Task = "task";
}

/// <summary>Per-room policy for when/how Athlon joins the discussion.</summary>
public sealed class RoomParticipationSettings
{
    /// <summary>on_call | teammate | facilitator | observer</summary>
    public string Mode { get; set; } = RoomParticipationModes.OnCall;

    /// <summary>0–100. Higher = more likely to speak without @mention (teammate/facilitator).</summary>
    public int Proactivity { get; set; } = 20;

    /// <summary>When true, only @agent/@athlon may trigger a reply (OnCall forces this).</summary>
    public bool RequireMention { get; set; } = true;

    /// <summary>Wait this long after the last human message before deciding (ms).</summary>
    public int DebounceMs { get; set; } = 1200;

    /// <summary>Minimum seconds between proactive (non-@) replies.</summary>
    public int MinIntervalSeconds { get; set; } = 30;

    /// <summary>Soft cap for light/chat replies (chars).</summary>
    public int MaxReplyChars { get; set; } = 500;

    public bool AllowHumor { get; set; }

    /// <summary>
    /// Facilitator only: minutes of human silence before one idle summarize.
    /// 0 = disabled. After summarizing, stays off until the next human message.
    /// </summary>
    public int AutoSummarizeOnIdleMinutes { get; set; }

    /// <summary>Minimum human messages in the room window before idle summarize may fire.</summary>
    public int IdleSummarizeMinMessages { get; set; } = 4;

    public static RoomParticipationSettings CreateDefault() => new();

    public static void Normalize(RoomParticipationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Mode = RoomParticipationModes.Normalize(settings.Mode);
        settings.Proactivity = Math.Clamp(settings.Proactivity, 0, 100);
        settings.DebounceMs = Math.Clamp(settings.DebounceMs, 0, 15_000);
        settings.MinIntervalSeconds = Math.Clamp(settings.MinIntervalSeconds, 0, 3600);
        settings.MaxReplyChars = Math.Clamp(settings.MaxReplyChars, 80, 4000);
        settings.AutoSummarizeOnIdleMinutes = Math.Clamp(settings.AutoSummarizeOnIdleMinutes, 0, 24 * 60);
        settings.IdleSummarizeMinMessages = Math.Clamp(settings.IdleSummarizeMinMessages, 1, 100);

        if (settings.Mode is RoomParticipationModes.OnCall or RoomParticipationModes.Observer)
        {
            settings.RequireMention = true;
        }

        if (settings.Mode is not RoomParticipationModes.Facilitator)
        {
            // Hard gate: only Facilitator may idle-summarize.
            settings.AutoSummarizeOnIdleMinutes = 0;
        }
    }
}

public sealed class RoomParticipationDecision
{
    public required string Action { get; init; }

    public required string Reason { get; init; }

    public required string ReplyStyle { get; init; }

    public int DelayMs { get; init; }

    public required RoomMessage Trigger { get; init; }

    /// <summary>Trigger text with @agent/@athlon stripped (may be empty).</summary>
    public string TaskText { get; init; } = "";

    public int MaxReplyChars { get; init; } = 500;

    public bool EnableTools { get; init; }
}

/// <summary>SSE payload: Athlon is composing a reply.</summary>
public sealed class RoomAgentTypingEvent
{
    public string RoomId { get; set; } = "";

    public bool Typing { get; set; }

    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}
