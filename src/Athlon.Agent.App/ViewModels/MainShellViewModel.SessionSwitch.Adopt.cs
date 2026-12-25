using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.ViewModels;

public partial class MainShellViewModel
{
    /// <summary>
    /// Completes a two-phase session load: awaits the full session payload and adopts it once the
    /// user can actually interact with the conversation. Awaiters (<see cref="EnsureDisplayedSessionReadyAsync"/>)
    /// are gated on this task, so a turn can never start from the metadata-only shell.
    /// </summary>
    private async Task LoadFullSessionAndAdoptAsync(
        string sessionId,
        int loadGeneration,
        IReadOnlyList<ChatMessage> displayMessages,
        bool preserveActiveTurn,
        Task firstPaintDone)
    {
        AgentSession? full;
        try
        {
            // Reported separately from the adopt below so the log shows which half of the
            // post-first-paint tail actually cost the time: deserialization or UI adoption.
            using (SessionSwitchProfiler.Measure(SessionSwitchPhases.FullSessionLoad))
            {
                full = await _sessionNavigation.LoadFullSessionAsync(sessionId).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Full session load failed for {sessionId}: {ex.Message}");
            if (IsSessionLoadCurrent(loadGeneration))
            {
                ShowShellToast(_loc["Shell_LoadConversationFailed"], ShellToastKind.Error);
            }

            return;
        }

        // The full payload is ready, but do not adopt it until the display page has been painted:
        // adopting earlier would make the ready-task complete while the timeline is still empty.
        await firstPaintDone.ConfigureAwait(true);

        // Paired with the Begin/Lower raised when first paint completed. This is where the adopt
        // continuation actually resumes, so the gap is the delay the UI thread imposed on it.
        SessionSwitchHotspotProfiler.Continue(AdoptMarker, _logger);

        if (full is null)
        {
            if (IsSessionLoadCurrent(loadGeneration))
            {
                ShowShellToast(_loc["Shell_LoadConversationFailed"], ShellToastKind.Error);
            }

            return;
        }

        if (!IsSessionLoadCurrent(loadGeneration))
        {
            return;
        }

        // While the session loaded, a running turn may have produced newer in-memory messages.
        // Prefer that live session over the (possibly older) on-disk snapshot so the delayed load
        // never rolls the conversation back.
        var adopted = full;
        if (preserveActiveTurn
            && _runtime.TryGetEntry(sessionId, out var live)
            && live.Session is not null
            && live.Session.UpdatedAt > full.UpdatedAt)
        {
            adopted = live.Session;
        }

        // We hold the full payload now: flip the entry back to SessionComplete so the flush path
        // may persist again (the guard in ReplaceDisplayAsync/FlushSessionCore depends on it), and
        // refresh the navigation cache so switching back skips the reload. The whole tail is one
        // `adopt` phase so the log can split "session.json loaded" (fullSessionLoad) from
        // "payload published to the UI" (adopt) instead of hiding both inside `total`.
        using (SessionSwitchProfiler.Measure(SessionSwitchPhases.Adopt))
        {
            // Re-check immediately before mutating: ClearContext / NewSession bump the generation
            // while this task may already be past the earlier gate with a stale full payload.
            if (!IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            _runtime.Attach(adopted, sessionComplete: true);
            if (!IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            adopted = await _sessionSurface.SyncModelCacheAsync(adopted).ConfigureAwait(true);
            _session = adopted;
            _sessionNavigation.UpdateCachedSession(adopted);

            // conversation.jsonl is a display cache. Always rematerialize from the human track when
            // the event log has content so OlderCursor / multi-page history stay event-backed
            // (event first-paint alone leaves OlderCursor null and never rewrites jsonl).
            var humanTrack = await _sessionSurface.LoadHumanTrackAsync(adopted).ConfigureAwait(true);
            if (humanTrack.Count > 0)
            {
                await AdoptRebuiltDisplayAsync(sessionId, adopted, loadGeneration, preserveActiveTurn)
                    .ConfigureAwait(true);
            }
            else if (displayMessages.Count > 0)
            {
                // Cleared event log: wipe a stale jsonl first-paint so Clear cannot resurrect.
                await AdoptRebuiltDisplayAsync(sessionId, adopted, loadGeneration, preserveActiveTurn)
                    .ConfigureAwait(true);
            }
        }
    }

    /// <summary>
    /// Rebuilds and paints the timeline for a session that had no display rows on disk. Kept out of
    /// the adopt scope's body so the scope reads as "publish the loaded payload" and this
    /// generation-guarded rebuild stays in one place.
    /// </summary>
    private async Task AdoptRebuiltDisplayAsync(
        string sessionId,
        AgentSession adopted,
        int loadGeneration,
        bool preserveActiveTurn)
    {
        if (!IsSessionLoadCurrent(loadGeneration))
        {
            return;
        }

        // Prefer the human track so switching onto a compacted session still shows pre-replace
        // dialogue when events.jsonl exists.
        var humanTrack = await _sessionSurface.LoadHumanTrackAsync(adopted).ConfigureAwait(true);
        await _runtime.ReplaceDisplayAsync(adopted, humanTrack).ConfigureAwait(true);
        if (!IsSessionLoadCurrent(loadGeneration))
        {
            return;
        }

        _sessionNavigation.InvalidateDisplayPage(sessionId);
        // Reload through the same snapshot path as first paint so the tail page, older cursor and
        // turn-start activity backfill stay on one source (human track when events.jsonl exists).
        var rebuilt = await _sessionNavigation.LoadSnapshotAsync(sessionId).ConfigureAwait(true);
        if (!IsSessionLoadCurrent(loadGeneration))
        {
            return;
        }

        var rebuiltMessages = rebuilt is { DisplayMessages.Count: > 0 }
            ? rebuilt.DisplayMessages
            : humanTrack.TakeLast(ConversationDisplayLimits.PageSize).ToArray();
        var rebuiltActivity = rebuilt is { ActivitySource.Count: > 0 }
            ? rebuilt.ActivitySource
            : rebuiltMessages;
        _olderDisplayCursor = rebuilt?.OlderDisplayCursor;
        _activeUi.UpdateSurfaceCursor(_olderDisplayCursor);

        // First paint already rendered this exact page: replaying it a second time would clear and
        // rebuild the whole timeline for identical pixels, which is both the largest remaining cost
        // of a switch and the reason the content blinks and loses its scroll position. Compare the
        // visible page only — the activity source is allowed to be longer when the page starts
        // mid-turn, and requiring it to equal the page forced a second replay that dropped the
        // turn's user row.
        if (!preserveActiveTurn
            && SessionDisplayEquivalence.AreEquivalent(_activeUi.DisplayMessagesSnapshot, rebuiltMessages))
        {
            ChatRenderTrace.Record(
                "adoptSkipped",
                $"session={sessionId} msgs={rebuiltMessages.Count} older={_olderDisplayCursor is not null}");
            if (_savedChatView is not null)
            {
                await _savedChatView.SetOlderMessagesAvailableAsync(_olderDisplayCursor is not null)
                    .ConfigureAwait(true);
            }

            return;
        }

        await _activeUi.HydrateDisplayAsync(
            adopted,
            rebuiltMessages,
            synthesizeInterruptedToolResults: false,
            activitySourceMessages: rebuiltActivity,
            preserveActiveTurn: preserveActiveTurn).ConfigureAwait(true);

        if (_savedChatView is not null)
        {
            await _savedChatView.SetOlderMessagesAvailableAsync(_olderDisplayCursor is not null)
                .ConfigureAwait(true);
        }
    }
}
