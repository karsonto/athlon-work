using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Memory;
using Athlon.Agent.Core.Plan;
using Athlon.Agent.Core.RuntimeDiagnostics;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.Services.ComputerUse;
using Athlon.Agent.App.Services.Diagnostics;
using Athlon.Agent.App.Services.SlashCommands;
using Athlon.Agent.App.Resources;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Skills;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Media;
using Athlon.Agent.App.Localization;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.Windows;
using Athlon.Agent.Infrastructure.Ssh;
using MaterialDesignThemes.Wpf;

namespace Athlon.Agent.App.ViewModels;

/// <summary>
/// Session switch orchestration: opening a session by id, loading and adopting its snapshot,
/// and applying the resulting shell chrome. Split out of the shell orchestration file.
/// </summary>
public partial class MainShellViewModel
{
    /// <summary>
    /// Marker name for the adopt await in <see cref="LoadSessionInternalAsync"/>. Distinct from
    /// <see cref="SessionSwitchPhases.Adopt"/> because the phase measures the adopt work while this
    /// measures how long the continuation waited for the UI thread to get back to it.
    /// </summary>
    private const string AdoptMarker = "adoptAwait";

    public async Task OpenSessionByIdAsync(string sessionId)
    {
        CurrentPage = AppPage.Chat;
        SessionSwitchProfiler.Begin(sessionId);
        SessionDirectoryLayout.ResetProbeStats();
        SessionSwitchHotspotProfiler.Reset();
        var switchStarted = Stopwatch.GetTimestamp();
        try
        {
            if (!string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
            {
                using (SessionSwitchProfiler.Measure(SessionSwitchPhases.Prepare))
                {
                    await PrepareSessionForSwitchAsync(_session).ConfigureAwait(true);
                }
            }

            await LoadSessionInternalAsync(sessionId);
        }
        finally
        {
            RecordDirectoryProbeStats();
            SessionSwitchProfiler.Complete(Stopwatch.GetElapsedTime(switchStarted).TotalMilliseconds);
        }
    }

    /// <summary>
    /// Opens the last durable conversation after cold start. Prefers
    /// <see cref="UiSettings.LastActiveSessionId"/>, then the newest history entry.
    /// </summary>
    private async Task RestoreLastActiveSessionAsync()
    {
        var sessionId = await ResolveLastActiveSessionIdAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(sessionId)
            || string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            return;
        }

        CurrentPage = AppPage.Chat;
        SessionSwitchProfiler.Begin(sessionId);
        SessionDirectoryLayout.ResetProbeStats();
        SessionSwitchHotspotProfiler.Reset();
        var switchStarted = Stopwatch.GetTimestamp();
        try
        {
            using (SessionSwitchProfiler.Measure(SessionSwitchPhases.Prepare))
            {
                await PrepareSessionForSwitchAsync(_session).ConfigureAwait(true);
            }

            await LoadSessionInternalAsync(sessionId, announceLoad: false).ConfigureAwait(true);
        }
        finally
        {
            RecordDirectoryProbeStats();
            SessionSwitchProfiler.Complete(Stopwatch.GetElapsedTime(switchStarted).TotalMilliseconds);
        }
    }

    private async Task<string?> ResolveLastActiveSessionIdAsync()
    {
        var sessions = await _storage.ListSessionsAsync().ConfigureAwait(true);
        if (sessions.Count == 0)
        {
            return null;
        }

        var lastActive = _appSettings.Ui.LastActiveSessionId?.Trim();
        if (!string.IsNullOrWhiteSpace(lastActive)
            && sessions.Any(entry => string.Equals(entry.Id, lastActive, StringComparison.Ordinal)))
        {
            return lastActive;
        }

        // ListSessionsAsync is ordered by UpdatedAt descending.
        return sessions[0].Id;
    }

    private void RememberLastActiveSession(AgentSession session) =>
        _ = RememberLastActiveSessionAsync(session);

    private async Task RememberLastActiveSessionAsync(AgentSession session)
    {
        if (string.IsNullOrWhiteSpace(session.Id))
        {
            return;
        }

        // Empty startup / New Chat shells must not overwrite the last real conversation.
        if (session.Messages.Count == 0
            && await _storage.LoadSessionAsync(session.Id).ConfigureAwait(false) is null)
        {
            return;
        }

        _appSettings.Ui.LastActiveSessionId = session.Id;
        _ = _storage.SaveSettingsAsync(_appSettings);
    }

    /// <summary>
    /// Attributes the nested-directory index builds performed during this switch to the sample.
    /// Both the cost and the count are reported: after the index is warm the count is the useful
    /// signal (a healthy switch does at most one build), while the cost covers the residual case
    /// where the first switch pays for the initial enumeration.
    /// </summary>
    private static void RecordDirectoryProbeStats()
    {
        var probes = SessionDirectoryLayout.ProbeCount;
        if (probes <= 0)
        {
            return;
        }

        SessionSwitchProfiler.Record(
            SessionSwitchPhases.DirectoryProbe,
            SessionDirectoryLayout.ProbeElapsed.TotalMilliseconds);
        SessionSwitchProfiler.RecordCount(SessionSwitchPhases.DirectoryProbe, probes);
    }

    private void CancelPendingSessionLoad() =>
        Interlocked.Increment(ref _sessionLoadGeneration);

    private bool IsSessionLoadCurrent(int loadGeneration) =>
        loadGeneration == Volatile.Read(ref _sessionLoadGeneration);

    private async Task LoadSessionInternalAsync(string sessionId, bool announceLoad = true)
    {
        var loadGeneration = Interlocked.Increment(ref _sessionLoadGeneration);
        IsLoadingSession = true;
        SetComposerStatus(_loc["Shell_LoadingConversation"]);
        try
        {
            SessionNavigationSnapshot? snapshot;
            using (SessionSwitchProfiler.Measure(SessionSwitchPhases.SnapshotLoad))
            {
                snapshot = await _sessionNavigation.LoadSnapshotAsync(sessionId).ConfigureAwait(true);
            }

            if (!IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            if (snapshot is null)
            {
                SetComposerStatus(null);
                if (announceLoad)
                {
                    ShowShellToast(_loc["Shell_LoadConversationFailed"], ShellToastKind.Error);
                }

                return;
            }

            // Preserve live Chat/Teams UI when this session is still running in the background.
            var preserveActiveTurn = IsSessionRunning(sessionId);
            // A session with a running turn already holds live in-memory state. Keep it instead of
            // downgrading the entry to the metadata shell (which would also clear SessionComplete
            // and suppress the turn's session.json writes while the background load is in flight).
            var attachedSession = snapshot.Session;
            if (preserveActiveTurn
                && _runtime.TryGetEntry(sessionId, out var runningEntry)
                && runningEntry.Session is not null)
            {
                attachedSession = runningEntry.Session;
            }
            else
            {
                _runtime.Attach(snapshot.Session, sessionComplete: !snapshot.SessionIsPartial);
            }

            SwitchDisplayedSession(attachedSession);
            _olderDisplayCursor = snapshot.OlderDisplayCursor;
            _activeUi.UpdateSurfaceCursor(_olderDisplayCursor);
            ApplyLoadedSessionChrome();

            if (!IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            var displayMessages = snapshot.DisplayMessages;
            var firstPaintDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _displayedSessionReady = LoadFullSessionAndAdoptAsync(
                sessionId,
                loadGeneration,
                displayMessages,
                preserveActiveTurn,
                firstPaintDone.Task);
            try
            {
                // First paint: the display page is enough to render the timeline. When the session
                // is still a metadata-only shell this shows history immediately instead of blocking
                // on the full session.json deserialization.
                await _activeUi.HydrateDisplayAsync(
                    _session,
                    displayMessages,
                    synthesizeInterruptedToolResults: false,
                    activitySourceMessages: snapshot.ActivitySource,
                    preserveActiveTurn: preserveActiveTurn).ConfigureAwait(true);

                _runtime.MarkHydrated(sessionId, _olderDisplayCursor);

                if (_savedChatView is not null)
                {
                    await _savedChatView.SetOlderMessagesAvailableAsync(
                        _olderDisplayCursor is not null).ConfigureAwait(true);
                }

                if (TeamsPageVm.IsTeamRunActive(sessionId))
                {
                    RefreshTeamComposerStatusForDisplayedSession();
                }
                else
                {
                    SetComposerStatus(null);
                }

                if (announceLoad)
                {
                    ShowShellToast(_loc.Format("Shell_LoadConversationDone", snapshot.Session.Title), ShellToastKind.Success);
                }

                // First paint is on screen: hide the loading overlay now instead of waiting for the
                // full payload. This is the point of the two-phase load — the timeline is visible
                // while session.json finishes loading in the background.
                SessionSwitchProfiler.RecordElapsed(SessionSwitchPhases.FirstPaint);
                IsLoadingSession = false;
                NotifyCommandStatesChanged();

                firstPaintDone.TrySetResult();
                // `tailWait` covers first paint → adopt completion. The `adoptAwait` marker is lowered
                // here and continued by the adopt task the moment it resumes, so the gap it reports is
                // time the adopt continuation spent queued behind other UI work rather than working.
                SessionSwitchHotspotProfiler.Begin(AdoptMarker);
                SessionSwitchHotspotProfiler.Lower(AdoptMarker);
                using (SessionSwitchProfiler.Measure(SessionSwitchPhases.TailWait))
                {
                    await _displayedSessionReady.ConfigureAwait(true);
                }
            }
            finally
            {
                // Never leave the adopt task (and any send awaiting it) hanging.
                firstPaintDone.TrySetResult();
            }

            if (!IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            ApplySessionWorkspace();
            UpdateDisplayedBusyState();
            RefreshTeamComposerStatusForDisplayedSession();
            _ = RunGuardedAsync(() => RestoreTeamPendingAskAsync(sessionId), "restore team question");
        }
        finally
        {
            if (IsSessionLoadCurrent(loadGeneration))
            {
                IsLoadingSession = false;
                if (TeamsPageVm.IsTeamRunActive(_displayedSessionId))
                {
                    RefreshTeamComposerStatusForDisplayedSession();
                }
                else if (!StatusFeedback.IsComposerStatusVisible
                    || StatusFeedback.ComposerStatusText == _loc["Shell_LoadingConversation"]
                    || StatusFeedback.ComposerStatusText.StartsWith("Teams ·", StringComparison.Ordinal))
                {
                    SetComposerStatus(null);
                }

                NotifyCommandStatesChanged();
            }
        }
    }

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

    /// <summary>
    /// Resolves once the displayed session's full payload has been adopted (or immediately when
    /// there is nothing to wait for). Turn-start paths await this so a metadata-only shell can
    /// never be used as the model context. Never throws: a failed background load already raised a
    /// toast from the load path, and letting it escape an async-void command would crash the shell.
    /// </summary>
    internal async Task EnsureDisplayedSessionReadyAsync()
    {
        var ready = _displayedSessionReady;
        if (ready is null || ready.IsCompleted)
        {
            return;
        }

        try
        {
            await ready.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Waiting for the displayed session to finish loading failed: {ex.Message}");
        }
    }

    private void ApplyLoadedSessionChrome()
    {
        CurrentSessionTitle = _session.Title;
        KnowledgePageVm.SetSession(_displayedSessionId);
        // Restore this conversation's draft instead of wiping it, so an A -> B -> A switch keeps
        // whatever the user had typed. With preservation off, fall back to the old clear-on-switch.
        if (_appSettings.Ui.PreserveSessionUiState)
        {
            ChatPage.RestoreComposerDraft(_displayedSessionId);
        }
        else
        {
            ChatPage.ComposerText = string.Empty;
        }
        PendingImageAttachments.Clear();
        PendingDocumentAttachments.Clear();
    }

    private void ConfigureWorkspaceWatcher() =>
        _workspaceBridge.ConfigureWatcher(
            _session,
            _workspaceContext,
            path => FileEditor.HandleExternalFileChange(path),
            () =>
            {
                RefreshAtCompletionSources();
                _ = _sshWorkspace.RefreshWorkspaceTreeAsync();
            });

    private void SwitchDisplayedSession(AgentSession session)
    {
        // Any pending full-session load belonged to the previous session; the load path sets a new
        // ready-task for the session it adopts. Non-load switches (new chat, clear) are ready
        // immediately because there is no payload to wait for.
        _displayedSessionReady = null;
        UnwireSessionUsageUi(_activeUi);
        _activeUi.SetDisplayed(false);
        _activeUi.Messages.CollectionChanged -= OnMessagesCollectionChanged;

        // The previous controller is intentionally kept in the LRU cache so switching back reuses
        // its rendered view models. Eviction is capacity-based (see SessionUiCache) and pinned
        // sessions stay put; explicit removal only happens on session delete.
        _displayedSessionId = session.Id;
        // Non-turn (UI) SSH callers resolve the slot of the session that is currently visible.
        _sshWorkspace.SetDefaultSession(_displayedSessionId);
        WorkspacePane.BindDisplayedSession(_displayedSessionId);
        _session = session;
        // Note: _runtime.Attach is intentionally NOT called here. Every caller (startup, new
        // session, switch, load) attaches first with the right SessionComplete flag; attaching
        // again with the default would clobber a metadata-only entry back to "complete".
        _activeUi = _uiCache.GetOrCreate(_displayedSessionId, RequestScrollToBottom, RequestScrollToBottomImmediate);
        WireSessionUsageUi(_activeUi);
        _activeUi.SetDisplayed(true);
        if (_activeUi.ChatView is null)
        {
            _activeUi.ChatView = _savedChatView;
        }

        _activeUi.Messages.CollectionChanged += OnMessagesCollectionChanged;
        OnPropertyChanged(nameof(Messages));
        OnPropertyChanged(nameof(HasChatMessages));
        OnPropertyChanged(nameof(QueuedTurns));
        OnPropertyChanged(nameof(HasQueuedTurns));
        UpdateDisplayedBusyState();
        RefreshTeamComposerStatusForDisplayedSession();

        KnowledgePageVm.SetSession(_displayedSessionId);
        _ = ComposerKnowledge.LoadForSessionAsync(_displayedSessionId);
        _ = ComposerHarness.LoadForSessionAsync(_displayedSessionId);
        DebugBar.RefreshFromActiveRun();
        // The plan card belongs to the session being displayed: refresh re-publishes the new
        // session's active plan, or clears the card for one that has no active plan.
        _planSurface.OnDisplayedSessionRefreshed();
        QuestionBar.RefreshFromActiveSession();
        RequestRefreshSessionHistory();
        RememberLastActiveSession(session);
    }

    /// <summary>
    /// Flushes durable state before leaving a session. Ephemeral startup shells (empty and never
    /// saved) are dropped so history navigation does not add a spurious "New Chat" index entry.
    /// </summary>
    /// <returns>True when the session remains in the runtime store after preparation.</returns>
    private async Task<bool> PrepareSessionForSwitchAsync(AgentSession session)
    {
        if (string.IsNullOrWhiteSpace(session.Id))
        {
            return false;
        }

        // Keep the outgoing conversation's draft text so switching back restores it.
        if (_appSettings.Ui.PreserveSessionUiState)
        {
            ChatPage.SaveComposerDraft(session.Id);
        }

        if (!await _sessionNavigation.ShouldPersistOnSwitchAsync(session).ConfigureAwait(true))
        {
            DiscardEphemeralSession(session.Id);
            return false;
        }

        await FlushSessionForSwitchAsync(session.Id).ConfigureAwait(true);
        return true;
    }

    private void DiscardEphemeralSession(string sessionId)
    {
        if (_uiCache.TryGet(sessionId, out var ui)
            && ui is not null
            && string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            ui.SetDisplayed(false);
        }

        _runtime.Remove(sessionId);
        // Keep the workspace pane bag (Terminal/Browser) until explicit delete or LRU eviction so
        // a later reopen of the same session id — or a mistaken ephemeral discard — does not kill
        // live ConPTY / browser tabs the user still expects to see.
        _sessionNavigation.Invalidate(sessionId);
    }

    /// <summary>
    /// Checkpoints mid-turn streaming text, flushes pending transcript rows, and invalidates
    /// navigation cache so the next load reads durable disk state.
    /// </summary>
    private async Task FlushSessionForSwitchAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        if (_uiCache.TryGet(sessionId, out var ui) && ui is not null)
        {
            if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
            {
                ui.SetDisplayed(false);
            }

            if (_sessionTurns.TurnHost.IsRunning(sessionId))
            {
                foreach (var message in ui.CaptureStreamingCheckpoint())
                {
                    // Durable history is the event log; conversation.jsonl is display-only.
                    if (_runtime.TryGetEntry(sessionId, out var entry) && entry.Session is not null)
                    {
                        var committed = await _sessionSurface
                            .CommitMessageAsync(entry.Session, message)
                            .ConfigureAwait(true);
                        _runtime.UpdateSession(committed);
                        if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
                        {
                            _session = committed;
                        }
                    }

                    await _runtime.UpsertAsync(sessionId, message).ConfigureAwait(true);
                }
            }
        }

        try
        {
            await _runtime.FlushSessionAsync(sessionId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Flush before session switch failed for {sessionId}: {ex.Message}");
        }

        // Keep the session payload so switching back does not deserialize session.json again, but
        // only when it is actually complete: a metadata-only shell must never be cached as a full
        // session (it would make the next switch skip the real load).
        if (_runtime.TryGetHydrated(sessionId, out var live)
            && live.SessionComplete
            && live.Session is not null)
        {
            _sessionNavigation.UpdateCachedSession(live.Session);
        }
        else
        {
            _sessionNavigation.Invalidate(sessionId);
        }

        // The conversation log may have grown during the turn, so the tail page is always stale.
        _sessionNavigation.InvalidateDisplayPage(sessionId);
    }
}
