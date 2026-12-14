using System.Collections.Concurrent;
using Athlon.Agent.Core.SubAgents;

namespace Athlon.Agent.Infrastructure.SubAgents;

public sealed class SubAgentRunControl : ISubAgentRunControl
{
    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    public CancellationToken Link(string toolCallId, CancellationToken parentToken)
    {
        var slot = _slots.GetOrAdd(toolCallId, static _ => new Slot());
        lock (slot)
        {
            slot.Cts?.Dispose();
            slot.Cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            return slot.Cts.Token;
        }
    }

    public bool TryGetToken(string toolCallId, out CancellationToken token)
    {
        token = default;
        if (!_slots.TryGetValue(toolCallId, out var slot))
        {
            return false;
        }

        lock (slot)
        {
            if (slot.Cts is null)
            {
                return false;
            }

            try
            {
                token = slot.Cts.Token;
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    public bool TryCancel(string toolCallId)
    {
        if (!_slots.TryGetValue(toolCallId, out var slot))
        {
            return false;
        }

        lock (slot)
        {
            slot.StopRequested = true;
            if (slot.Cts is null)
            {
                return true;
            }

            try
            {
                if (!slot.Cts.IsCancellationRequested)
                {
                    slot.Cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            return true;
        }
    }

    public bool IsStopRequested(string toolCallId) =>
        _slots.TryGetValue(toolCallId, out var slot) && slot.StopRequested;

    public void Complete(string toolCallId)
    {
        if (!_slots.TryRemove(toolCallId, out var slot))
        {
            return;
        }

        lock (slot)
        {
            slot.Cts?.Dispose();
            slot.Cts = null;
        }
    }

    private sealed class Slot
    {
        public CancellationTokenSource? Cts;
        public volatile bool StopRequested;
    }
}
