using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Athlon.Agent.Infrastructure.Room;

/// <summary>
/// Facilitator idle summarize: one shot per human activity window.
/// After a summarize fires, stays disarmed until the next human message.
/// </summary>
public sealed class RoomIdleSummarizeScheduler : IAsyncDisposable
{
    private readonly RoomParticipationStore _participationStore;
    private readonly RoomStore _roomStore;
    private readonly ILogger<RoomIdleSummarizeScheduler> _logger;
    private readonly ConcurrentDictionary<string, RoomIdleState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    private Func<string, RoomParticipationDecision, CancellationToken, Task>? _onIdleSummarize;

    public RoomIdleSummarizeScheduler(
        RoomParticipationStore participationStore,
        RoomStore roomStore,
        ILogger<RoomIdleSummarizeScheduler> logger)
    {
        _participationStore = participationStore;
        _roomStore = roomStore;
        _logger = logger;
    }

    public void SetHandler(Func<string, RoomParticipationDecision, CancellationToken, Task>? handler) =>
        _onIdleSummarize = handler;

    /// <summary>Call for every non-agent room message.</summary>
    public void NotifyHumanMessage(string roomId, RoomMessage message)
    {
        if (string.IsNullOrWhiteSpace(roomId) || message is null)
        {
            return;
        }

        if (string.Equals(message.SenderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(message.Kind, "agent", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        RoomParticipationSettings settings;
        try
        {
            settings = _participationStore.GetOrCreate(roomId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Idle scheduler failed to load settings for {RoomId}", roomId);
            return;
        }

        if (!IsEligible(settings))
        {
            CancelTimer(roomId);
            return;
        }

        var humanTotal = 0;
        try
        {
            humanTotal = _roomStore.GetMessages(roomId).Count(m =>
                !string.Equals(m.SenderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(m.Kind, "agent", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            humanTotal = 0;
        }

        var state = _states.GetOrAdd(roomId, _ => new RoomIdleState());
        CancellationTokenSource cts;
        int delayMs;
        lock (state.Gate)
        {
            state.Armed = true;
            state.HumanMessageCount = Math.Max(state.HumanMessageCount + 1, humanTotal);
            state.LastHumanMessage = CloneMessage(message);
            state.TimerCts?.Cancel();
            state.TimerCts?.Dispose();
            cts = new CancellationTokenSource();
            state.TimerCts = cts;
            delayMs = checked(settings.AutoSummarizeOnIdleMinutes * 60_000);
        }

        _ = Task.Run(() => WaitThenMaybeSummarizeAsync(roomId, delayMs, cts));
    }

    public void CancelRoom(string roomId)
    {
        CancelTimer(roomId);
        _states.TryRemove(roomId, out _);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var key in _states.Keys.ToArray())
        {
            CancelRoom(key);
        }

        return ValueTask.CompletedTask;
    }

    private async Task WaitThenMaybeSummarizeAsync(string roomId, int delayMs, CancellationTokenSource cts)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        RoomParticipationSettings settings;
        try
        {
            settings = _participationStore.GetOrCreate(roomId);
        }
        catch
        {
            return;
        }

        if (!IsEligible(settings) || _onIdleSummarize is null)
        {
            return;
        }

        RoomMessage? trigger;
        var state = _states.GetOrAdd(roomId, _ => new RoomIdleState());
        lock (state.Gate)
        {
            if (state.TimerCts != cts)
            {
                return;
            }

            state.TimerCts = null;
            if (!state.Armed || state.LastHumanMessage is null)
            {
                return;
            }

            if (state.HumanMessageCount < Math.Max(1, settings.IdleSummarizeMinMessages))
            {
                return;
            }

            // Disarm immediately so a second timeout cannot fire without new human chat.
            state.Armed = false;
            trigger = CloneMessage(state.LastHumanMessage);
        }

        cts.Dispose();

        var decision = new RoomParticipationDecision
        {
            Action = RoomParticipationActions.LightReply,
            Reason = "idle_summarize",
            ReplyStyle = RoomReplyStyles.Summarize,
            DelayMs = 400,
            Trigger = trigger!,
            TaskText = "请根据房间最近讨论做一个简短总结：共识、未决问题、下一步建议。",
            MaxReplyChars = settings.MaxReplyChars,
            EnableTools = false
        };

        try
        {
            await _onIdleSummarize(roomId, decision, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Idle summarize failed for {RoomId}", roomId);
            // Stay disarmed until next human message (plan: no repeat without human chat).
        }
    }

    private void CancelTimer(string roomId)
    {
        if (!_states.TryGetValue(roomId, out var state))
        {
            return;
        }

        lock (state.Gate)
        {
            state.TimerCts?.Cancel();
            state.TimerCts?.Dispose();
            state.TimerCts = null;
        }
    }

    private static bool IsEligible(RoomParticipationSettings settings)
    {
        RoomParticipationSettings.Normalize(settings);
        return settings.Mode == RoomParticipationModes.Facilitator
               && settings.AutoSummarizeOnIdleMinutes > 0;
    }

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

    private sealed class RoomIdleState
    {
        public object Gate { get; } = new();

        public bool Armed { get; set; }

        public int HumanMessageCount { get; set; }

        public RoomMessage? LastHumanMessage { get; set; }

        public CancellationTokenSource? TimerCts { get; set; }
    }
}
