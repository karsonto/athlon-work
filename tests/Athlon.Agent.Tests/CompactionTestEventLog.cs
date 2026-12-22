using Athlon.Agent.Core;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Tests;

internal static class CompactionTestEventLog
{
    public static async Task<IReadOnlyList<ChatMessage>> LoadHumanTrackAsync(string sessionId)
    {
        var events = await NullSessionEventStore.Instance.LoadAsync(sessionId).ConfigureAwait(false);
        return SurfaceProjector.ProjectHumanTrack(events);
    }

    public static async Task CommitModelSurfaceAsync(
        string sessionId,
        IReadOnlyList<ChatMessage> previousMessages,
        IReadOnlyList<ChatMessage> nextModelMessages)
    {
        var store = NullSessionEventStore.Instance;
        await store.LoadOrSynthesizeAsync(sessionId, previousMessages).ConfigureAwait(false);
        var events = await store.LoadAsync(sessionId).ConfigureAwait(false);
        var current = SurfaceProjector.ProjectModelSurface(events);
        var nextIds = nextModelMessages.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
        var shadowed = current.Where(message => !nextIds.Contains(message.Id)).ToList();
        var currentIds = current.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
        var appended = nextModelMessages.Where(message => !currentIds.Contains(message.Id)).ToList();

        if (shadowed.Count > 0)
        {
            var sourceSeqs = new List<long>(shadowed.Count);
            var shadowedIds = new List<string>(shadowed.Count);
            foreach (var message in shadowed)
            {
                shadowedIds.Add(message.Id);
                if (SurfaceProjector.FindModelSurfaceSeq(events, message.Id) is { } seq)
                {
                    sourceSeqs.Add(seq);
                }
            }

            if (sourceSeqs.Count > 0)
            {
                var replacement = appended.FirstOrDefault() ?? nextModelMessages[0];
                var nextSeq = await store.PeekNextSeqAsync(sessionId).ConfigureAwait(false);
                await store.AppendAsync(
                        sessionId,
                        SessionEvent.SurfaceReplace(
                            nextSeq,
                            replacement,
                            SurfaceOp.CreateReplace(sourceSeqs.Min(), sourceSeqs.Max()),
                            sourceSeqs,
                            shadowedIds))
                    .ConfigureAwait(false);
                appended = appended.Where(message => message.Id != replacement.Id).ToList();
            }
        }

        foreach (var message in appended)
        {
            var nextSeq = await store.PeekNextSeqAsync(sessionId).ConfigureAwait(false);
            await store.AppendAsync(sessionId, SessionEvent.MessageAppend(nextSeq, message))
                .ConfigureAwait(false);
        }
    }
}
