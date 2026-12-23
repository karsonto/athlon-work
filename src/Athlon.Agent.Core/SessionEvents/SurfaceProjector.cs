using Athlon.Agent.Core.Compaction;

namespace Athlon.Agent.Core.SessionEvents;

/// <summary>
/// Folds an append-only <see cref="SessionEvent"/> log into the model surface and human transcript track.
/// </summary>
public static class SurfaceProjector
{
    /// <summary>
    /// Model-visible history: MessageAppend nodes with SurfaceReplace / DeleteTurn / Clear applied.
    /// </summary>
    public static IReadOnlyList<ChatMessage> ProjectModelSurface(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        FoldModelSurface(events, out var order, out var bySeq);
        return ChatMessageSurface.DistinctById(order.Select(seq => bySeq[seq]).ToArray());
    }

    /// <summary>
    /// Human transcript (DSH append-origin projection): every <see cref="SessionEventKind.MessageAppend"/>
    /// body in log order, including messages later shadowed on the model surface. Compaction
    /// <see cref="SessionEventKind.SurfaceReplace"/> nodes are included only when they carry a
    /// Summary checkpoint marker — model-only replaces (e.g. pruned bodies) stay off this track.
    /// User-initiated <see cref="SessionEventKind.SurfaceDeleteTurn"/> / <see cref="SessionEventKind.SurfaceClear"/>
    /// apply here (intentional erasure).
    /// </summary>
    public static IReadOnlyList<ChatMessage> ProjectHumanTrack(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var messages = new List<ChatMessage>();
        var cleared = false;
        foreach (var evt in events.OrderBy(e => e.Seq))
        {
            if (evt.Kind == SessionEventKind.SurfaceClear)
            {
                messages.Clear();
                cleared = true;
                continue;
            }

            if (evt.Kind == SessionEventKind.SurfaceDeleteTurn
                && !string.IsNullOrWhiteSpace(evt.DeletedUserMessageId))
            {
                ApplyDeleteTurnToList(messages, evt.DeletedUserMessageId!);
                continue;
            }

            if (cleared && evt.Kind != SessionEventKind.MessageAppend
                && !IsSummaryReplace(evt))
            {
                continue;
            }

            if (evt.Kind == SessionEventKind.MessageAppend && evt.Message is not null)
            {
                UpsertHumanMessage(messages, evt.Message);
                continue;
            }

            if (IsSummaryReplace(evt))
            {
                UpsertHumanMessage(messages, evt.Message!);
                continue;
            }

            // Same-id model refresh (tool running → final, etc.): update the append-origin row so
            // the human track does not keep the placeholder forever (DSH content projection).
            if (evt.Kind == SessionEventKind.SurfaceReplace && evt.Message is not null)
            {
                ApplyInPlaceContentUpdate(messages, evt);
            }
        }

        return messages;
    }

    private static void ApplyInPlaceContentUpdate(List<ChatMessage> messages, SessionEvent evt)
    {
        var replacement = evt.Message!;
        var targets = new HashSet<string>(StringComparer.Ordinal) { replacement.Id };
        if (evt.ShadowedMessageIds is { Count: > 0 })
        {
            foreach (var id in evt.ShadowedMessageIds)
            {
                targets.Add(id);
            }
        }

        var updated = false;
        for (var i = 0; i < messages.Count; i++)
        {
            if (!targets.Contains(messages[i].Id))
            {
                continue;
            }

            if (!updated)
            {
                messages[i] = replacement;
                updated = true;
                continue;
            }

            messages.RemoveAt(i);
            i--;
        }
    }

    private static void UpsertHumanMessage(List<ChatMessage> messages, ChatMessage message)
    {
        var index = -1;
        for (var i = 0; i < messages.Count; i++)
        {
            if (!string.Equals(messages[i].Id, message.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (index < 0)
            {
                messages[i] = message;
                index = i;
                continue;
            }

            messages.RemoveAt(i);
            i--;
        }

        if (index < 0)
        {
            messages.Add(message);
        }
    }

    private static bool IsSummaryReplace(SessionEvent evt) =>
        evt.Kind == SessionEventKind.SurfaceReplace
        && evt.Message is not null
        && SummaryMessageBuilder.IsSummaryMessage(evt.Message);

    private static void ApplyDeleteTurnToList(List<ChatMessage> messages, string userMessageId)
    {
        var start = -1;
        for (var i = 0; i < messages.Count; i++)
        {
            if (string.Equals(messages[i].Id, userMessageId, StringComparison.Ordinal)
                && messages[i].Role == MessageRole.User)
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return;
        }

        var endExclusive = messages.Count;
        for (var i = start + 1; i < messages.Count; i++)
        {
            if (messages[i].Role == MessageRole.User)
            {
                endExclusive = i;
                break;
            }
        }

        messages.RemoveRange(start, endExclusive - start);
    }

    /// <summary>
    /// True when model surface message ids and contents match <paramref name="expected"/> (order-sensitive).
    /// </summary>
    public static bool ModelSurfaceMatches(
        IReadOnlyList<SessionEvent> events,
        IReadOnlyList<ChatMessage> expected)
    {
        var projected = ProjectModelSurface(events);
        if (projected.Count != expected.Count)
        {
            return false;
        }

        for (var i = 0; i < projected.Count; i++)
        {
            if (!string.Equals(projected[i].Id, expected[i].Id, StringComparison.Ordinal)
                || projected[i].Role != expected[i].Role
                || !string.Equals(projected[i].Content, expected[i].Content, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Seq of the model-surface node whose message id equals <paramref name="messageId"/>, if any.
    /// </summary>
    public static long? FindModelSurfaceSeq(IReadOnlyList<SessionEvent> events, string messageId)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return null;
        }

        FoldModelSurface(events, out var order, out var bySeq);
        foreach (var seq in order)
        {
            if (string.Equals(bySeq[seq].Id, messageId, StringComparison.Ordinal))
            {
                return seq;
            }
        }

        return null;
    }

    private static void FoldModelSurface(
        IReadOnlyList<SessionEvent> events,
        out List<long> order,
        out Dictionary<long, ChatMessage> bySeq)
    {
        // seq -> message for nodes currently on the surface, order = insertion order among active seqs
        order = new List<long>();
        bySeq = new Dictionary<long, ChatMessage>();

        foreach (var evt in events.OrderBy(e => e.Seq))
        {
            switch (evt.Kind)
            {
                case SessionEventKind.MessageAppend when evt.Message is not null:
                    // Compaction audit rows are log/display-only — keep them off the model surface
                    // (DSH: non-surface event types must not enter the fold).
                    if (evt.Message.Role == MessageRole.Compaction)
                    {
                        break;
                    }

                    ApplyAppend(order, bySeq, evt);
                    break;

                case SessionEventKind.SurfaceReplace when evt.Message is not null:
                    ApplyReplace(order, bySeq, evt);
                    break;

                case SessionEventKind.SurfaceClear:
                    order.Clear();
                    bySeq.Clear();
                    break;

                case SessionEventKind.SurfaceDeleteTurn when !string.IsNullOrWhiteSpace(evt.DeletedUserMessageId):
                    ApplyDeleteTurn(order, bySeq, evt.DeletedUserMessageId!);
                    break;
            }
        }
    }

    private static void ApplyAppend(
        List<long> order,
        Dictionary<long, ChatMessage> bySeq,
        SessionEvent evt)
    {
        var message = evt.Message!;
        if (bySeq.ContainsKey(evt.Seq))
        {
            bySeq[evt.Seq] = message;
            return;
        }

        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(bySeq[order[i]].Id, message.Id, StringComparison.Ordinal))
            {
                // Same id appended again (retry / concurrent commit): keep the original slot.
                bySeq[order[i]] = message;
                return;
            }
        }

        order.Add(evt.Seq);
        bySeq[evt.Seq] = message;
    }

    private static void ApplyReplace(
        List<long> order,
        Dictionary<long, ChatMessage> bySeq,
        SessionEvent evt)
    {
        var remove = new HashSet<long>();
        if (evt.SourceEventSeqs is { Count: > 0 })
        {
            foreach (var seq in evt.SourceEventSeqs)
            {
                remove.Add(seq);
            }
        }
        else if (evt.SurfaceOp is { } op
                 && string.Equals(op.Op, SurfaceOp.Replace, StringComparison.Ordinal))
        {
            foreach (var seq in order)
            {
                if (seq >= op.StartSeq && seq <= op.EndSeq)
                {
                    remove.Add(seq);
                }
            }
        }

        if (evt.ShadowedMessageIds is { Count: > 0 })
        {
            foreach (var kv in bySeq)
            {
                if (evt.ShadowedMessageIds.Contains(kv.Value.Id, StringComparer.Ordinal))
                {
                    remove.Add(kv.Key);
                }
            }
        }

        var insertAt = order.Count;
        for (var i = 0; i < order.Count; i++)
        {
            if (!remove.Contains(order[i]))
            {
                continue;
            }

            insertAt = Math.Min(insertAt, i);
        }

        order.RemoveAll(remove.Contains);
        foreach (var seq in remove)
        {
            bySeq.Remove(seq);
        }

        order.Insert(Math.Min(insertAt, order.Count), evt.Seq);
        bySeq[evt.Seq] = evt.Message!;
    }

    private static void ApplyDeleteTurn(
        List<long> order,
        Dictionary<long, ChatMessage> bySeq,
        string userMessageId)
    {
        var start = -1;
        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(bySeq[order[i]].Id, userMessageId, StringComparison.Ordinal)
                && bySeq[order[i]].Role == MessageRole.User)
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return;
        }

        var endExclusive = order.Count;
        for (var i = start + 1; i < order.Count; i++)
        {
            if (bySeq[order[i]].Role == MessageRole.User)
            {
                endExclusive = i;
                break;
            }
        }

        for (var i = endExclusive - 1; i >= start; i--)
        {
            bySeq.Remove(order[i]);
            order.RemoveAt(i);
        }
    }
}
