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
using Athlon.Agent.App.Services.Chat;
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
/// Session lifecycle: create, clear/compact context, open, delete and load sessions, plus the
/// per-session usage/scroll wiring that hangs off them. Split out of the shell orchestration
/// file.
/// </summary>
public partial class MainShellViewModel
{
    [RelayCommand]
    private Task NewSession() => CreateNewSessionAsync(workspacePath: null, workspaceId: null);

    [RelayCommand(CanExecute = nameof(CanNewSessionInWorkspace))]
    private Task NewSessionInWorkspace(AgentRecordGroupViewModel? group)
    {
        if (!CanNewSessionInWorkspace(group) || group is null)
        {
            return Task.CompletedTask;
        }

        return CreateNewSessionAsync(group.WorkspacePath, group.ActiveWorkspaceId);
    }

    private static bool CanNewSessionInWorkspace(AgentRecordGroupViewModel? group) =>
        group is { HasWorkspace: true };

    private async Task CreateNewSessionAsync(string? workspacePath, string? workspaceId)
    {
        CancelPendingSessionLoad();
        IsLoadingSession = false;
        var previousSession = _session;
        var preservePrevious = await PrepareSessionForSwitchAsync(previousSession).ConfigureAwait(true);
        _ = _agentRuntime.TryRecordSessionTrainingDataAsync(previousSession);
        _session = AgentSession.Create("New Chat");
        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            _session = _session.WithWorkspace(workspacePath, workspaceId);
        }

        _olderDisplayCursor = null;
        _runtime.Attach(_session, hydrated: true);
        SwitchDisplayedSession(_session);
        // Shared WebChatView keeps the previous session DOM unless we hydrate empty.
        // Without this, the first send only appends and old history stays visible.
        _activeUi.UpdateSurfaceCursor(null);
        await _activeUi.HydrateDisplayAsync(
            _session,
            Array.Empty<ChatMessage>(),
            synthesizeInterruptedToolResults: false).ConfigureAwait(true);
        if (_savedChatView is not null)
        {
            await _savedChatView.SetOlderMessagesAvailableAsync(false).ConfigureAwait(true);
        }

        CurrentSessionTitle = _session.Title;
        ComposerText = string.Empty;
        PendingImageAttachments.Clear();
        PendingDocumentAttachments.Clear();
        UpdateDisplayedBusyState();
        CurrentPage = AppPage.Chat;
        KnowledgePageVm.SetSession(_displayedSessionId);
        _ = ComposerKnowledge.LoadForSessionAsync(_displayedSessionId);
        _ = ComposerHarness.LoadForSessionAsync(_displayedSessionId);
        ApplySessionWorkspace();
        if (preservePrevious)
        {
            _runtime.UpdateSession(previousSession);
        }

        await _storage.SaveSessionAsync(_session);
        _sessionNavigation.Invalidate(_session.Id);
        await RefreshSessionHistoryAsync();
        NotifyCommandStatesChanged();
    }

    [RelayCommand(CanExecute = nameof(CanClearContext), FlowExceptionsToTaskScheduler = true)]
    private Task ClearContextAsync() => ClearDisplayedContextAsync();

    private async Task ClearDisplayedContextAsync()
    {
        if (!_notifier.ConfirmYesNo("Shell_ClearContextTitle", "Shell_ClearContextMessage"))
        {
            return;
        }

        try
        {
            // Invalidate any in-flight two-phase load. Without this, a late
            // LoadFullSessionAndAdoptAsync can Attach the pre-clear transcript and — for sessions
            // whose conversation.jsonl was empty (common for migrated / no-workspace history) —
            // AdoptRebuiltDisplayAsync rewrites the just-cleared UI and disk from the stale payload.
            CancelPendingSessionLoad();
            _displayedSessionReady = null;

            if (IsSessionRunning(_displayedSessionId))
            {
                StopSession(_displayedSessionId);
            }

            _session = await _sessionSurface.CommitClearAsync(_session).ConfigureAwait(true);
            _olderDisplayCursor = null;
            _runtime.DiscardPending(_displayedSessionId);
            PendingImageAttachments.Clear();
            PendingDocumentAttachments.Clear();
            // Drop the task plan and the approved plan artifacts together: the plan is now durable on
            // disk, so clearing only one of the two would let the plan be re-injected on the next switch.
            await _planArtifactsClearer.ClearAsync(_session.Id).ConfigureAwait(true);

            // Mark SessionComplete before ReplaceDisplay: during two-phase load the entry may still
            // be partial, and ReplaceDisplayAsync no-ops when SessionComplete is false — leaving a
            // stale conversation.jsonl that the next cold switch would resurrect.
            _runtime.Attach(_session, hydrated: true, sessionComplete: true);
            await _runtime.ReplaceDisplayAsync(_session, Array.Empty<ChatMessage>()).ConfigureAwait(true);
            _sessionNavigation.Invalidate(_session.Id);
            // Drop cached replay shards / in-page DOM snapshots for this session so a fast
            // session-switch restore cannot put the pre-clear transcript back on screen.
            _activeUi.ReplayCache?.Remove(_session.Id);
            _activeUi.ChatView?.InvalidateSessionSnapshotInPage(_session.Id);
            _activeUi.UpdateSurfaceCursor(null);

            await _activeUi.HydrateDisplayAsync(
                _session,
                Array.Empty<ChatMessage>(),
                synthesizeInterruptedToolResults: false).ConfigureAwait(true);
            if (_savedChatView is not null)
            {
                await _savedChatView.SetOlderMessagesAvailableAsync(false).ConfigureAwait(true);
            }

            NotifyCommandStatesChanged();
            await RefreshSessionHistoryAsync().ConfigureAwait(true);
            // The stored prompt measurement describes the payload that was just discarded. Clearing it
            // keeps the emptied meter from being inflated back to the old size, then recompute so the
            // ring reflects the empty conversation immediately.
            _compactionService.ClearPromptPressure(_session.Id);
            RefreshContextOccupancy();
            ShowShellToast(_loc["Shell_ClearContextDone"], ShellToastKind.Success);
        }
        catch (Exception ex)
        {
            ShowShellToast(ex.Message, ShellToastKind.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCompactContext))]
    private Task CompactContextAsync() => CompactDisplayedContextAsync();

    private async Task CompactDisplayedContextAsync()
    {
        if (!_notifier.ConfirmYesNo("Shell_CompactContextTitle", "Shell_CompactContextMessage"))
        {
            return;
        }

        _compactionCts?.Cancel();
        _compactionCts?.Dispose();
        _compactionCts = new CancellationTokenSource();
        var compactionToken = _compactionCts.Token;
        IsCompacting = true;
        NotifyComposerCompactionStateChanged();
        _activeUi.BeginManualCompactionBubble();
        NotifyCommandStatesChanged();

        try
        {
            ManualCompactionResult result;
            try
            {
                await _runtime.FlushSessionAsync(_session.Id, compactionToken).ConfigureAwait(true);
                result = await _compactionService.CompactAsync(_session, compactionToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                _activeUi.CancelManualCompactionBubble();
                ShowShellToast(_loc["Shell_CompactContextCancelled"], ShellToastKind.Info);
                return;
            }
            catch (Exception ex)
            {
                _activeUi.DismissManualCompactionBubble();
                ShowShellToast(ex.Message, ShellToastKind.Error);
                return;
            }

            if (!result.Compacted)
            {
                _activeUi.DismissManualCompactionBubble();
                ShowShellToast(_loc["Shell_CompactContextFailed"], ShellToastKind.Error);
                return;
            }

            _session = result.Session;
            _runtime.DiscardPending(_session.Id);
            // Keep the human track on disk/UI; do not flatten display to the model surface.
            var humanTrack = await _sessionSurface.LoadHumanTrackAsync(_session).ConfigureAwait(true);
            await _runtime.ReplaceDisplayAsync(_session, humanTrack).ConfigureAwait(true);
            _runtime.Attach(_session, hydrated: true, _olderDisplayCursor);
            _sessionNavigation.Invalidate(_session.Id);
            _activeUi.DismissManualCompactionBubble();
            await _activeUi.HydrateDisplayAsync(
                _session,
                humanTrack,
                synthesizeInterruptedToolResults: false).ConfigureAwait(true);

            SessionUsageLine = SessionUsageFormatter.Format(_sessionUsageAccumulator.Get(_displayedSessionId));
            RefreshContextOccupancy();
            ShowShellToast(_loc["Shell_CompactContextDone"], ShellToastKind.Success);
            await RefreshSessionHistoryAsync().ConfigureAwait(true);
        }
        finally
        {
            IsCompacting = false;
            _compactionCts?.Dispose();
            _compactionCts = null;
            NotifyComposerCompactionStateChanged();
            NotifyCommandStatesChanged();
        }
    }

    private bool TryCancelCompaction()
    {
        if (!IsCompacting)
        {
            return false;
        }

        CancelCompaction();
        return true;
    }

    private void CancelCompaction()
    {
        if (!IsCompacting)
        {
            return;
        }

        _compactionCts?.Cancel();
    }

    private void NotifyComposerCompactionStateChanged()
    {
        ContextOccupancy.IsCompacting = IsCompacting;
        OnPropertyChanged(nameof(IsComposerStopVisible));
        OnPropertyChanged(nameof(IsComposerSendVisible));
        CompactContextCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
    }

    private bool CanCompactContext() => Messages.Count > 0 && !IsBusy && !IsCompacting;

    private bool CanClearContext() => Messages.Count > 0 && !IsBusy;

    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasChatMessages));
        ClearContextCommand.NotifyCanExecuteChanged();
        CompactContextCommand.NotifyCanExecuteChanged();

        // HasChatMessages drives a DataTrigger that shrinks the chat WebView to 2x2 and hides it, so
        // a Clear narrows the viewport that the render pipeline sees. Recorded for every action
        // (including the Clear/refill pair a session switch performs) because the resulting window of
        // "not renderable" is one of the ways a render request can be dropped on the floor.
        if (e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Remove)
        {
            ChatRenderTrace.Record(
                "messagesCleared",
                $"count={Messages.Count} action={e.Action} hasChatMessages={HasChatMessages}");
        }
        else if (e.Action == NotifyCollectionChangedAction.Add && Messages.Count == 1)
        {
            // First message of a (re)fill: the moment the 2x2 viewport is restored, and therefore the
            // last chance for the size trigger to rescue a render that was dropped while it was small.
            ChatRenderTrace.Record("messagesRefilled", $"hasChatMessages={HasChatMessages}");
        }

        if (IsBusy && e.Action == NotifyCollectionChangedAction.Add)
        {
            _chatScroll.ScrollToBottom();
        }
    }

    private void NotifyCommandStatesChanged()
    {
        SendCommand.NotifyCanExecuteChanged();
        ClearContextCommand.NotifyCanExecuteChanged();
        CompactContextCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasChatMessages));
    }

    private void OnQueuedTurnsChanged(string sessionId)
    {
        if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(QueuedTurns));
            OnPropertyChanged(nameof(HasQueuedTurns));
        }
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task LoadSessionAsync(SessionHistoryItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        // Skill Hub / Knowledge / Teams / Settings keep the current session selected.
        // Clicking that same row should still return to the chat timeline.
        if (string.Equals(item.Id, _displayedSessionId, StringComparison.Ordinal))
        {
            CurrentPage = AppPage.Chat;
            return;
        }

        SessionSwitchProfiler.Begin(item.Id);
        SessionDirectoryLayout.ResetProbeStats();
        var switchStarted = Stopwatch.GetTimestamp();
        try
        {
            var previousSession = _session;
            bool preservePrevious;
            using (SessionSwitchProfiler.Measure(SessionSwitchPhases.Prepare))
            {
                preservePrevious = await PrepareSessionForSwitchAsync(previousSession).ConfigureAwait(true);
            }

            _ = _agentRuntime.TryRecordSessionTrainingDataAsync(previousSession);
            await LoadSessionInternalAsync(item.Id);
            if (preservePrevious)
            {
                _runtime.UpdateSession(previousSession);
            }

            CurrentPage = AppPage.Chat;
        }
        finally
        {
            RecordDirectoryProbeStats();
            SessionSwitchProfiler.Complete(Stopwatch.GetElapsedTime(switchStarted).TotalMilliseconds);
        }
    }

    /// <summary>
    /// Persists a new sidebar title for <paramref name="item"/>. Only the <see cref="AgentSession.Title"/>
    /// changes: the live in-memory session is updated too, otherwise the next
    /// <c>PrepareSessionForSwitchAsync</c> flush would write the stale title back over the rename.
    /// The row keeps its old title until the write succeeds, then the sidebar refreshes from disk.
    /// </summary>
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task RenameSessionAsync(SessionHistoryItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var title = (item.RenameDraft ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (title.Length == 0)
        {
            item.CancelRename();
            return;
        }

        if (string.Equals(title, item.Title, StringComparison.Ordinal))
        {
            item.CancelRename();
            return;
        }

        try
        {
            if (string.Equals(item.Id, _displayedSessionId, StringComparison.Ordinal))
            {
                // The displayed session holds the authoritative in-memory copy; retitle it directly.
                _session = _session.WithTitle(title);
                _runtime.UpdateSession(_session);
                CurrentSessionTitle = _session.Title;
                await _storage.SaveSessionAsync(_session).ConfigureAwait(true);
            }
            else
            {
                var stored = await _storage.LoadSessionAsync(item.Id).ConfigureAwait(true);
                if (stored is null)
                {
                    item.CancelRename();
                    ShowShellToast(_loc.Format("Shell_RenameSessionFailedStatus", item.Title), ShellToastKind.Error);
                    return;
                }

                await _storage.SaveSessionAsync(stored.WithTitle(title)).ConfigureAwait(true);
                _sessionNavigation.UpdateCachedSession(stored.WithTitle(title));
            }
        }
        catch (Exception ex)
        {
            // Report rather than let this escape the AsyncRelayCommand and crash the dispatcher.
            item.CancelRename();
            _notifier.Warning("Shell_RenameSessionFailedTitle", "Shell_RenameSessionFailedMessage", item.Title, ex.Message);
            ShowShellToast(_loc.Format("Shell_RenameSessionFailedStatus", ex.Message), ShellToastKind.Error);
            return;
        }

        item.ApplyTitle(title);
        RequestRefreshSessionHistory();
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task DeleteSessionAsync(SessionHistoryItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (!_notifier.ConfirmYesNo("Shell_DeleteConversationTitle", "Shell_DeleteConversationMessage", item.Title))
        {
            return;
        }

        if (_sessionTurns.TurnHost.IsRunning(item.Id))
        {
            _sessionTurns.TurnHost.Cancel(item.Id);
        }

        TeamsPageVm.CancelActiveTeamRun(item.Id);
        _sessionTurns.TurnHost.ClearQueue(item.Id);
        _sessionTurns.QueuedTurnPresenter.RemoveSession(item.Id);

        _runtime.Remove(item.Id);
        WorkspacePane.RemoveSession(item.Id);
        await _sshWorkspace.DisconnectSessionAsync(item.Id).ConfigureAwait(true);

        string? workspaceKey = null;
        try
        {
            var existing = await _storage.LoadSessionAsync(item.Id).ConfigureAwait(true);
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(existing.ActiveWorkspaceId))
                {
                    workspaceKey = existing.ActiveWorkspaceId;
                }
                else if (!string.IsNullOrWhiteSpace(existing.ActiveWorkspace))
                {
                    workspaceKey = MemoryScopeResolver.HashPath(existing.ActiveWorkspace);
                }
            }
        }
        catch
        {
            // Fall back to active workspace when resolving the deleted session fails.
        }

        try
        {
            await _longTermMemory.DeleteSessionMemoryAsync(workspaceKey, item.Id).ConfigureAwait(true);
        }
        catch
        {
            // Session deletion must succeed even if memory cleanup fails.
        }

        // Clear tasks/plan artifacts before deleting the directory: the clearer writes an empty
        // tasks.json, which would recreate the directory we just removed.
        // Its task-list notification triggers an async refresh (fire-and-forget on the dispatcher)
        // that would reopen tasks.json and rebuild the directory, racing the delete below. That is
        // the sharing violation behind "tasks.json is being used by another process", so mute the
        // notification for this window; the post-delete session switch reloads the composer anyway.
        _suppressTaskListRefresh = true;
        try
        {
            await _planArtifactsClearer.ClearAsync(item.Id).ConfigureAwait(true);
            await _storage.DeleteSessionAsync(item.Id);
        }
        catch (Exception ex)
        {
            // Report rather than let this escape the AsyncRelayCommand and crash the dispatcher.
            _notifier.Warning("Shell_DeleteFailedTitle", "Shell_DeleteFailedMessage", item.Title, ex.Message);
            ShowShellToast(_loc.Format("Shell_DeleteFailedStatus", ex.Message), ShellToastKind.Error);
            return;
        }
        finally
        {
            _suppressTaskListRefresh = false;
        }
        _sessionNavigation.Invalidate(item.Id);
        ChatPage.ForgetComposerDraft(item.Id);
        if (string.Equals(_appSettings.Ui.LastActiveSessionId, item.Id, StringComparison.Ordinal))
        {
            _appSettings.Ui.LastActiveSessionId = null;
            _ = _storage.SaveSettingsAsync(_appSettings);
        }

        if (string.Equals(_session.Id, item.Id, StringComparison.Ordinal))
        {
            _session = AgentSession.Create("New Chat");
            _olderDisplayCursor = null;
            _runtime.Attach(_session, hydrated: true);
            SwitchDisplayedSession(_session);
            _activeUi.UpdateSurfaceCursor(null);
            await _activeUi.HydrateDisplayAsync(
                _session,
                Array.Empty<ChatMessage>(),
                synthesizeInterruptedToolResults: false).ConfigureAwait(true);
            if (_savedChatView is not null)
            {
                await _savedChatView.SetOlderMessagesAvailableAsync(false).ConfigureAwait(true);
            }

            CurrentSessionTitle = _session.Title;
            ComposerText = string.Empty;
            PendingImageAttachments.Clear();
            PendingDocumentAttachments.Clear();
            ApplySessionWorkspace();
            CurrentPage = AppPage.Chat;
        }

        await RefreshSessionHistoryAsync();
        ShowShellToast(_loc["Shell_DeleteConversationDone"], ShellToastKind.Success);
        NotifyCommandStatesChanged();
    }

    public void AddPendingImages(IEnumerable<ImageAttachment> images) =>
        ChatPage.AddPendingImages(images);

    private void RequestScrollToBottom() => _chatScroll.ScrollToBottom();

    private void RequestScrollToBottomImmediate() => _chatScroll.ScrollToBottomImmediate();

    private int _forkInProgress;
    private int _deleteChatInProgress;

    private void OnForkChatRequested(object? sender, string messageId) =>
        _ = ForkChatFromMessageAsync(messageId);

    private void OnDeleteChatRequested(object? sender, string messageId) =>
        _ = DeleteChatFromMessageAsync(messageId);

    /// <summary>
    /// Live user bubbles keep the id minted by <c>AddUserMessage</c>; delete / fork / rewrite
    /// must address the durable transcript id for the same turn.
    /// </summary>
    private string ResolveDisplayedTimelineMessageId(
        string? messageId,
        IReadOnlyList<ChatMessage> humanTrack)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return messageId ?? string.Empty;
        }

        var displayed = new List<DisplayedTimelineMessage>(_activeUi.Messages.Count);
        foreach (var message in _activeUi.Messages)
        {
            if (message.IsHiddenPlaceholder || string.IsNullOrWhiteSpace(message.MessageId))
            {
                continue;
            }

            var role = message.IsUser
                ? MessageRole.User
                : message.IsTool
                    ? MessageRole.Tool
                    : MessageRole.Assistant;
            displayed.Add(new DisplayedTimelineMessage(message.MessageId, role, message.Content ?? string.Empty));
        }

        return SessionDisplayedUserIdResolver.Resolve(messageId, displayed, humanTrack);
    }

    private void OnExpandCompactionRequested(object? sender, string messageId) =>
        _ = ExpandCompactionAsync(messageId);

    private void OnReportDownloadRequested(object? sender, ReportDownloadRequest request) =>
        _ = DownloadReportAsync(request);

    private async Task ExpandCompactionAsync(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        try
        {
            await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
            var expanded = await _sessionSurface.ExpandSummaryAsync(_session, messageId).ConfigureAwait(true);
            var human = await _sessionSurface.LoadHumanTrackAsync(_session).ConfigureAwait(true);
            await _activeUi.HydrateDisplayAsync(
                _session,
                human,
                synthesizeInterruptedToolResults: false).ConfigureAwait(true);
            ShowShellToast(
                expanded.UnresolvedSummaryIds.Count > 0
                    ? _loc["Chat_ForkPartialHistory"]
                    : _loc.Format("Chat_ExpandCompactionDone", expanded.ExpandedMessages.Count),
                expanded.UnresolvedSummaryIds.Count > 0 ? ShellToastKind.Info : ShellToastKind.Success);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Expand compaction failed: {ex.Message}");
            ShowShellToast(_loc["Chat_DeleteFailed"], ShellToastKind.Error);
        }
    }

    private async Task DownloadReportAsync(ReportDownloadRequest request)
    {
        try
        {
            await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
            var message = _session.Messages.FirstOrDefault(item =>
                string.Equals(item.Id, request.MessageId, StringComparison.Ordinal)
                && item.Role == MessageRole.Assistant);
            if (message is null || string.IsNullOrWhiteSpace(message.Content))
            {
                ShowShellToast(_loc["Chat_DownloadEmpty"], ShellToastKind.Info);
                return;
            }

            var images = new List<ImageAttachment>();
            foreach (var item in _session.Messages)
            {
                BrowserScreenshotMarkdown.Collect(item.ImageAttachments, images);
            }

            var word = string.Equals(request.Format, "docx", StringComparison.Ordinal);
            var dialog = new SaveFileDialog
            {
                Title = _loc["Chat_DownloadDialogTitle"],
                FileName = _loc["Chat_DownloadDefaultName"] + (word ? ".docx" : ".md"),
                Filter = word ? _loc["Chat_DownloadWordFilter"] : _loc["Chat_DownloadMarkdownFilter"],
                DefaultExt = word ? ".docx" : ".md",
                AddExtension = true
            };
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            if (word)
            {
                ReportDocumentExporter.WriteDocx(dialog.FileName, message.Content, images);
            }
            else
            {
                ReportDocumentExporter.WriteMarkdown(dialog.FileName, message.Content, images);
            }
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Download report failed: {ex.Message}");
            ShowShellToast(_loc.Format("Chat_DownloadFailed", ex.Message), ShellToastKind.Error);
        }
    }

    private async Task DeleteChatFromMessageAsync(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId) || Interlocked.Exchange(ref _deleteChatInProgress, 1) == 1)
        {
            return;
        }

        try
        {
            if (IsBusy)
            {
                ShowShellToast(_loc["Chat_DeleteBusy"], ShellToastKind.Info);
                return;
            }

            if (!_notifier.ConfirmYesNo("Chat_DeleteTitle", "Chat_DeleteMessage"))
            {
                return;
            }

            await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
            // Delete targets the human track (shadowed pre-compact turns are still visible there).
            var humanBefore = await _sessionSurface.LoadHumanTrackAsync(_session).ConfigureAwait(true);
            messageId = ResolveDisplayedTimelineMessageId(messageId, humanBefore);
            if (SessionMessageDelete.TryRemoveUserTurn(humanBefore, messageId) is null
                && SessionMessageDelete.TryRemoveUserTurn(_session.Messages, messageId) is null)
            {
                ShowShellToast(_loc["Chat_DeleteFailed"], ShellToastKind.Error);
                return;
            }

            CancelPendingSessionLoad();
            _displayedSessionReady = null;

            _session = await _sessionSurface.CommitDeleteTurnAsync(_session, messageId).ConfigureAwait(true);
            _olderDisplayCursor = null;
            _runtime.DiscardPending(_displayedSessionId);
            var display = await _sessionSurface.LoadHumanTrackAsync(_session).ConfigureAwait(true);
            await _runtime.ReplaceDisplayAsync(_session, display).ConfigureAwait(true);
            _runtime.Attach(_session, hydrated: true);
            _sessionNavigation.Invalidate(_session.Id);
            _activeUi.ReplayCache?.Remove(_session.Id);
            _activeUi.ChatView?.InvalidateSessionSnapshotInPage(_session.Id);
            _activeUi.UpdateSurfaceCursor(null);

            await _activeUi.HydrateDisplayAsync(
                _session,
                display,
                synthesizeInterruptedToolResults: false).ConfigureAwait(true);
            if (_savedChatView is not null)
            {
                await _savedChatView.SetOlderMessagesAvailableAsync(false).ConfigureAwait(true);
            }

            NotifyCommandStatesChanged();
            await RefreshSessionHistoryAsync().ConfigureAwait(true);
            _compactionService.ClearPromptPressure(_session.Id);
            RefreshContextOccupancy();
            ShowShellToast(_loc["Chat_DeleteDone"], ShellToastKind.Success);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Delete chat message failed: {ex.Message}");
            ShowShellToast(_loc["Chat_DeleteFailed"], ShellToastKind.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _deleteChatInProgress, 0);
        }
    }

    private async Task ForkChatFromMessageAsync(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId) || Interlocked.Exchange(ref _forkInProgress, 1) == 1)
        {
            return;
        }

        try
        {
            await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
            var source = _session;
            // Fork from the human track so pre-compact turns remain forkable after replace.
            var humanTrack = await _sessionSurface.LoadHumanTrackAsync(source).ConfigureAwait(true);
            messageId = ResolveDisplayedTimelineMessageId(messageId, humanTrack);
            var slice = SessionFork.TrySlice(humanTrack, messageId)
                ?? SessionFork.TrySlice(source.Messages, messageId);
            if (slice is null)
            {
                ShowShellToast(_loc["Chat_ForkFailed"], ShellToastKind.Error);
                return;
            }

            var materialized = await _composer.MaterializeForkAsync(source, slice).ConfigureAwait(true);
            await _storage.SaveSessionAsync(materialized.Session).ConfigureAwait(true);
            _sessionNavigation.Invalidate(materialized.Session.Id);

            var preservePrevious = await PrepareSessionForSwitchAsync(source).ConfigureAwait(true);
            await LoadSessionInternalAsync(materialized.Session.Id).ConfigureAwait(true);
            if (preservePrevious)
            {
                _runtime.UpdateSession(source);
            }

            if (!string.Equals(_displayedSessionId, materialized.Session.Id, StringComparison.Ordinal))
            {
                return;
            }

            ComposerText = slice.ComposerMessage.Content ?? string.Empty;
            if (materialized.ComposerImages.Count > 0)
            {
                AddPendingImages(materialized.ComposerImages);
            }

            if (materialized.UnresolvedSummaryIds.Count > 0)
            {
                ShowShellToast(_loc["Chat_ForkPartialHistory"], ShellToastKind.Info);
            }

            await RefreshSessionHistoryAsync().ConfigureAwait(true);
            NotifyCommandStatesChanged();
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Fork chat failed: {ex.Message}");
            ShowShellToast(_loc["Chat_ForkFailed"], ShellToastKind.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _forkInProgress, 0);
        }
    }

    private async void OnOlderMessagesRequested(object? sender, EventArgs e)
    {
        if (_olderHistoryLoadInProgress
            || _olderDisplayCursor is not { } cursor
            || _savedChatView is not { } chatView)
        {
            return;
        }

        _olderHistoryLoadInProgress = true;
        try
        {
            var sessionId = _displayedSessionId;
            var loadGeneration = Volatile.Read(ref _sessionLoadGeneration);
            var page = await _sessionNavigation.LoadOlderDisplayPageAsync(
                sessionId,
                cursor,
                cancellationToken: CancellationToken.None).ConfigureAwait(true);
            if (!string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal)
                || !IsSessionLoadCurrent(loadGeneration))
            {
                return;
            }

            _olderDisplayCursor = page.OlderCursor;
            _runtime.SetOlderDisplayCursor(sessionId, _olderDisplayCursor);
            await _activeUi.PrependDisplayMessagesAsync(
                page.Messages,
                _olderDisplayCursor,
                _activeUi.ShowToolCalls,
                _olderDisplayCursor is not null).ConfigureAwait(true);
            _runtime.MarkHydrated(sessionId, _olderDisplayCursor);
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Loading older chat history failed: {ex.Message}");
            await chatView.SetOlderMessagesAvailableAsync(_olderDisplayCursor is not null).ConfigureAwait(true);
        }
        finally
        {
            _olderHistoryLoadInProgress = false;
        }
    }

    private void WireSessionUsageUi(SessionTurnUiController ui)
    {
        var sessionId = _displayedSessionId;
        ui.OnUsageRecorded = snapshot =>
            RunOnUi(() =>
            {
                if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
                {
                    SessionUsageLine = SessionUsageFormatter.Format(snapshot);
                }
            });
        ui.OnContextBudgetUpdated = (budget, pressure) =>
            RunOnUi(() =>
            {
                if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
                {
                    ContextOccupancy.Apply(budget, pressure);
                }
            });
        ui.OnOverflowRetrySkipped = () =>
            RunOnUi(() =>
            {
                if (!string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
                {
                    return;
                }

                ContextOccupancy.ApplyOverflow();
                ShowShellToast(_loc["Chat_OverflowRetrySkipped"], ShellToastKind.Info);
            });
        ui.TurnFilesPublished += OnTurnFilesPublished;
        SessionUsageLine = SessionUsageFormatter.Format(_sessionUsageAccumulator.Get(_displayedSessionId));
        RefreshContextOccupancy();
    }

    private void UnwireSessionUsageUi(SessionTurnUiController ui)
    {
        ui.OnUsageRecorded = null;
        ui.OnContextBudgetUpdated = null;
        ui.OnOverflowRetrySkipped = null;
        ui.TurnFilesPublished -= OnTurnFilesPublished;
    }

    private void OnTurnFilesPublished(string entryId, IReadOnlyList<ModifiedFileViewModel> files)
    {
        RunOnUi(() =>
        {
            FillMissingWriteDiffsFromWorkspace(files);
            WorkspacePane.RefreshChanges(entryId, files);
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.InvokeAsync(action);
    }

    private void RefreshContextOccupancy() =>
        _ = RunGuardedAsync(RefreshContextOccupancyAsync, "context occupancy refresh");

    private async Task RefreshContextOccupancyAsync()
    {
        // Token accounting needs the real message list; wait out a partial session load instead of
        // measuring an empty history.
        await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);

        var session = _session;
        var sessionId = session.Id;

        ContextBudgetSnapshot budget;
        try
        {
            // Never run PrepareForTurn / BuildRuntimeContext (sync-over-async) on the UI thread —
            // contributors use GetAwaiter().GetResult() and deadlock the WPF sync context.
            budget = await Task.Run(() => _compactionService.ComputeBudget(session))
                .ConfigureAwait(true);
        }
        catch
        {
            return;
        }

        if (!string.Equals(_displayedSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        var pressure = ContextPressureEvaluator.Evaluate(
            budget,
            _appSettings.ContextCompaction.DynamicCompaction);
        ContextOccupancy.Apply(budget, pressure);
    }
}
