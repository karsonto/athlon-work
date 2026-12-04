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

    /// <summary>Direct questions / asks for help or explanation.</summary>
    private static readonly Regex QuestionRegex = new(
        @"[?？]"
        + @"|吗[?？\s!！.。]*$"
        + @"|呢[?？\s!！.。]*$"
        + @"|么[?？\s!！.。]*$"
        + @"|吧[?？\s!！.。]*$"
        + @"|\b(how|what|why|when|where|who|which|whose|whom|can you|could you|would you|will you|should we|should i|do you|does anyone|anyone know|is it|are we|please|help me|any idea|thoughts on|what about|how about)\b"
        + @"|(怎么|如何|为何|为什么|啥|哪个|哪些|哪里|哪儿|谁|有没有|有木有|能否|可否|是否|会不会|要不要|该不该|行不行|好不好|对不对|是不是|可行不|可以不|好使不|管用不|靠谱不|合适不|行不|好不|对不|是不|怎么办|怎么样|咋办|咋整|求教|请教|麻烦|帮我|帮忙|看看|看下|瞅瞅|解释一下|说明一下|确认一下|问一下|想问|请问|求解|求问)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Open discussion invites that are not always phrased as questions.</summary>
    private static readonly Regex DiscussionRegex = new(
        @"\b(wdyt|any thoughts|thoughts\?|feedback|opinions?|suggestions?|ideas?|brainstorm|let'?s discuss|what do you think)\b"
        + @"|(大家觉得|你们觉得|你觉得|有人知道|有没有人|谁知道|谁会|谁能|一起看看|一起看下|讨论一下|商量一下|评估一下|分析一下|对比一下|建议一下|给个意见|给点意见|怎么看|如何看|咋看|有何高见)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TechRegex = new(
        @"\b(error|bug|exception|timeout|stack|nullref|segfault|crash|panic|fail(?:ed|ure)?|broken|build|compile|deploy|release|api|endpoint|pr|mr|ci|cd|docker|k8s|kubernetes|ssh|sql|http|https|json|yaml|npm|yarn|pnpm|pipeline|lint|test|unit|e2e|500|502|503|504|404|401|403|npe|oom|latency|perf|performance|refactor|merge|conflict|rebase|commit|branch|repo|git|jwt|oauth|cors|ssl|tls|websocket|grpc|redis|kafka|mq|queue|cache|db|database|schema|migration|null|undefined|nan|debug|trace|log)\b"
        + @"|(报错|异常|超时|失败|挂了|崩了|卡住|卡死|接口|工作区|沙箱|编译|构建|打包|部署|发布|日志|堆栈|空指针|内存|泄漏|慢|卡顿|性能|重构|冲突|合并|分支|仓库|鉴权|登录|权限|证书|数据库|表结构|迁移|缓存|队列|联调|回归|单测|用例|缺陷|缺陷单|线上|生产|预发|灰度|回滚|热修|hotfix)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex GreetingRegex = new(
        @"^(hi|hello|hey|你好|嗨|哈喽|早上好|晚上好|在吗|在不在|hello\s*everyone)[\s!！.。～~]*$",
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
                // Bare @agent/@athlon: reply to the prior room thread (no fixed tip).
                return new RoomParticipationDecision
                {
                    Action = RoomParticipationActions.LightReply,
                    Reason = "mention_empty",
                    ReplyStyle = RoomReplyStyles.Clarify,
                    DelayMs = 500,
                    Trigger = trigger,
                    TaskText = "",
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
        var isQuestion = QuestionRegex.IsMatch(taskText);
        var isDiscussion = DiscussionRegex.IsMatch(taskText);
        if (isQuestion)
        {
            score += 40;
        }

        if (isDiscussion)
        {
            score += 30;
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
                || taskText.Contains("小结", StringComparison.Ordinal)
                || taskText.Contains("梳理", StringComparison.Ordinal)
                || taskText.Contains("summary", StringComparison.OrdinalIgnoreCase)
                || taskText.Contains("recap", StringComparison.OrdinalIgnoreCase)))
        {
            score += 45;
        }

        // Proactivity 0 → need ~85 score; 100 → need ~0 score (more willing than before).
        var threshold = 85 - (settings.Proactivity * 0.85);
        if (score < threshold)
        {
            return Silence(trigger, $"score_{score}_lt_{threshold:0}", settings, taskText);
        }

        var style = settings.Mode == RoomParticipationModes.Facilitator
            && score >= 70
                ? RoomReplyStyles.Summarize
                : (isQuestion || isDiscussion)
                    ? RoomReplyStyles.Clarify
                    : RoomReplyStyles.ShortChat;

        // Once we already chose to speak: tech + task-like → full tools.
        // Proactivity only gates whether we speak (score threshold), not tool access.
        var wantsTools = TechRegex.IsMatch(taskText) && LooksLikeTask(taskText);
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
