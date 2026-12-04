using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Athlon.Agent.App.Services.Room;

/// <summary>
/// Debounces room messages and decides whether Athlon should speak (silence / light / full turn).
/// </summary>
public sealed class RoomParticipationRouter : IAsyncDisposable
{
    internal static readonly Regex MentionRegex = new(
        @"@(?:agent|athlon)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex QuestionRegex = new(
        @"[?？]|吗[?？\s]*$|呢[?？\s]*$|\b(how|what|why|when|where|who|can you|could you|please)\b|(怎么|如何|为什么|啥|哪个|有没有|能否|帮我|看看)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TechRegex = new(
        @"\b(error|bug|exception|timeout|stack|nullref|build|compile|deploy|api|pr|ci|docker|ssh|sql|http|500|502|404)\b|(报错|异常|超时|失败|接口|工作区|沙箱|编译|部署|日志)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex GreetingRegex = new(
        @"^(hi|hello|hey|你好|嗨|哈喽|早上好|晚上好|在吗)[\s!！.。]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly RoomParticipationStore _store;
    private readonly ILogger<RoomParticipationRouter> _logger;
    private readonly ConcurrentDictionary<string, RoomBuffer> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, RoomParticipationDecision, CancellationToken, Task>? _onDecision;

    public RoomParticipationRouter(
        RoomParticipationStore store,
        ILogger<RoomParticipationRouter> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>Invoked after debounce with the participation decision (may be Silence).</summary>
    public void SetDecisionHandler(Func<string, RoomParticipationDecision, CancellationToken, Task>? handler) =>
        _onDecision = handler;

    public void Enqueue(string roomId, RoomMessage message)
    {
        if (string.IsNullOrWhiteSpace(roomId) || message is null)
        {
            return;
        }

        if (string.Equals(message.SenderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var settings = _store.GetOrCreate(roomId);
        var buffer = _buffers.GetOrAdd(roomId, _ => new RoomBuffer());
        CancellationTokenSource cts;
        int debounceMs;
        lock (buffer.Gate)
        {
            buffer.Pending.Add(CloneMessage(message));
            buffer.DebounceCts?.Cancel();
            buffer.DebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            buffer.DebounceCts = cts;
            // @agent should feel snappy; still batch rapid follow-ups briefly.
            var mentioned = !string.IsNullOrWhiteSpace(message.Text)
                && MentionRegex.IsMatch(message.Text);
            debounceMs = mentioned
                ? Math.Min(settings.DebounceMs, 400)
                : settings.DebounceMs;
        }

        _ = Task.Run(() => DebounceThenDecideAsync(roomId, debounceMs, cts));
    }

    public void MarkAgentSpoke(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return;
        }

        var buffer = _buffers.GetOrAdd(roomId, _ => new RoomBuffer());
        lock (buffer.Gate)
        {
            buffer.LastSpokeAt = DateTimeOffset.UtcNow;
        }
    }

    public void CancelRoom(string roomId)
    {
        if (!_buffers.TryGetValue(roomId, out var buffer))
        {
            return;
        }

        lock (buffer.Gate)
        {
            buffer.DebounceCts?.Cancel();
            buffer.DebounceCts?.Dispose();
            buffer.DebounceCts = null;
            buffer.Pending.Clear();
        }
    }

    public ValueTask DisposeAsync()
    {
        foreach (var key in _buffers.Keys.ToArray())
        {
            CancelRoom(key);
        }

        _buffers.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>Pure decision helper (also used by tests).</summary>
    public static RoomParticipationDecision Decide(
        RoomParticipationSettings settings,
        IReadOnlyList<RoomMessage> batch,
        DateTimeOffset? lastSpokeAt,
        DateTimeOffset now)
    {
        RoomParticipationSettings.Normalize(settings);
        if (batch.Count == 0)
        {
            return Silence(DummyTrigger(), "empty_batch", settings);
        }

        var trigger = batch[^1];
        var text = trigger.Text ?? string.Empty;
        var mentioned = MentionRegex.IsMatch(text);
        var taskText = mentioned ? MentionRegex.Replace(text, string.Empty).Trim() : text.Trim();

        if (settings.Mode == RoomParticipationModes.Observer)
        {
            return Silence(trigger, "observer", settings, taskText);
        }

        if (mentioned)
        {
            if (string.IsNullOrWhiteSpace(taskText) && trigger.Attachments.Count == 0)
            {
                return new RoomParticipationDecision
                {
                    Action = RoomParticipationActions.FullAgentTurn,
                    Reason = "mention_empty",
                    ReplyStyle = RoomReplyStyles.Clarify,
                    DelayMs = 400,
                    Trigger = trigger,
                    TaskText = taskText,
                    MaxReplyChars = settings.MaxReplyChars,
                    EnableTools = false
                };
            }

            return new RoomParticipationDecision
            {
                Action = RoomParticipationActions.FullAgentTurn,
                Reason = "mentioned",
                ReplyStyle = LooksLikeTask(taskText) ? RoomReplyStyles.Task : RoomReplyStyles.ShortChat,
                DelayMs = 600,
                Trigger = trigger,
                TaskText = taskText,
                MaxReplyChars = settings.MaxReplyChars,
                EnableTools = true
            };
        }

        var requireMention = settings.RequireMention
            || settings.Mode == RoomParticipationModes.OnCall;
        if (requireMention)
        {
            return Silence(trigger, "require_mention", settings, taskText);
        }

        if (settings.Mode is not (RoomParticipationModes.Teammate or RoomParticipationModes.Facilitator))
        {
            return Silence(trigger, "mode_blocks", settings, taskText);
        }

        if (settings.MinIntervalSeconds > 0
            && lastSpokeAt is { } spoke
            && (now - spoke).TotalSeconds < settings.MinIntervalSeconds)
        {
            return Silence(trigger, "min_interval", settings, taskText);
        }

        if (string.IsNullOrWhiteSpace(taskText) && trigger.Attachments.Count == 0)
        {
            return Silence(trigger, "no_text", settings, taskText);
        }

        if (GreetingRegex.IsMatch(taskText))
        {
            return Silence(trigger, "greeting", settings, taskText);
        }

        // Human-to-human @ without Athlon — stay quiet.
        if (trigger.MentionedSenderIds.Count > 0)
        {
            return Silence(trigger, "human_mention_only", settings, taskText);
        }

        var score = 0;
        if (QuestionRegex.IsMatch(taskText))
        {
            score += 35;
        }

        if (TechRegex.IsMatch(taskText))
        {
            score += 40;
        }

        if (trigger.Attachments.Count > 0)
        {
            score += 25;
        }

        if (settings.Mode == RoomParticipationModes.Facilitator
            && (taskText.Contains("总结", StringComparison.Ordinal)
                || taskText.Contains("归纳", StringComparison.Ordinal)
                || taskText.Contains("summary", StringComparison.OrdinalIgnoreCase)))
        {
            score += 45;
        }

        // Proactivity 0 → need ~100 score; 100 → need ~20 score.
        var threshold = 100 - (settings.Proactivity * 0.8);
        if (score < threshold)
        {
            return Silence(trigger, $"score_{score}_lt_{threshold:0}", settings, taskText);
        }

        var style = settings.Mode == RoomParticipationModes.Facilitator
            && score >= 70
                ? RoomReplyStyles.Summarize
                : QuestionRegex.IsMatch(taskText)
                    ? RoomReplyStyles.Clarify
                    : RoomReplyStyles.ShortChat;

        var wantsTools = TechRegex.IsMatch(taskText) && settings.Proactivity >= 50 && LooksLikeTask(taskText);
        return new RoomParticipationDecision
        {
            Action = wantsTools
                ? RoomParticipationActions.FullAgentTurn
                : RoomParticipationActions.LightReply,
            Reason = $"proactive_score_{score}",
            ReplyStyle = style,
            DelayMs = 900 + Math.Min(taskText.Length * 8, 2000),
            Trigger = trigger,
            TaskText = taskText,
            MaxReplyChars = settings.MaxReplyChars,
            EnableTools = wantsTools
        };
    }

    private async Task DebounceThenDecideAsync(string roomId, int debounceMs, CancellationTokenSource cts)
    {
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        List<RoomMessage> batch;
        DateTimeOffset? lastSpoke;
        var buffer = _buffers.GetOrAdd(roomId, _ => new RoomBuffer());
        lock (buffer.Gate)
        {
            if (buffer.DebounceCts != cts)
            {
                return;
            }

            batch = buffer.Pending.ToList();
            buffer.Pending.Clear();
            lastSpoke = buffer.LastSpokeAt;
            buffer.DebounceCts = null;
        }

        cts.Dispose();

        if (batch.Count == 0 || _onDecision is null)
        {
            return;
        }

        RoomParticipationSettings settings;
        try
        {
            settings = _store.GetOrCreate(roomId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load participation settings for {RoomId}", roomId);
            return;
        }

        var decision = Decide(settings, batch, lastSpoke, DateTimeOffset.UtcNow);
        try
        {
            await _onDecision(roomId, decision, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Participation decision handler failed for {RoomId}", roomId);
        }
    }

    private static bool LooksLikeTask(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("改", StringComparison.Ordinal)
            || text.Contains("修", StringComparison.Ordinal)
            || text.Contains("写", StringComparison.Ordinal)
            || text.Contains("实现", StringComparison.Ordinal)
            || text.Contains("跑", StringComparison.Ordinal)
            || text.Contains("执行", StringComparison.Ordinal)
            || text.Contains("fix", StringComparison.OrdinalIgnoreCase)
            || text.Contains("implement", StringComparison.OrdinalIgnoreCase)
            || text.Contains("create", StringComparison.OrdinalIgnoreCase)
            || text.Contains("run ", StringComparison.OrdinalIgnoreCase)
            || text.Contains("帮我", StringComparison.Ordinal);
    }

    private static RoomParticipationDecision Silence(
        RoomMessage trigger,
        string reason,
        RoomParticipationSettings settings,
        string? taskText = null) =>
        new()
        {
            Action = RoomParticipationActions.Silence,
            Reason = reason,
            ReplyStyle = RoomReplyStyles.ShortChat,
            DelayMs = 0,
            Trigger = trigger,
            TaskText = taskText ?? (trigger.Text ?? string.Empty),
            MaxReplyChars = settings.MaxReplyChars,
            EnableTools = false
        };

    private static RoomMessage DummyTrigger() => new()
    {
        Id = "none",
        SenderId = "system",
        DisplayName = "system",
        Kind = "text",
        Text = ""
    };

    private static RoomMessage CloneMessage(RoomMessage message) => new()
    {
        Id = message.Id,
        SenderId = message.SenderId,
        DisplayName = message.DisplayName,
        Kind = message.Kind,
        Text = message.Text,
        Attachments = message.Attachments.ToList(),
        MentionedSenderIds = message.MentionedSenderIds.ToList(),
        CreatedAt = message.CreatedAt
    };

    private sealed class RoomBuffer
    {
        public object Gate { get; } = new();

        public List<RoomMessage> Pending { get; } = new();

        public CancellationTokenSource? DebounceCts { get; set; }

        public DateTimeOffset? LastSpokeAt { get; set; }
    }
}
