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
/// Turn/plan event handlers and mode changes that drive the shell surface: turn state, task
/// lists, plan cards and approved-plan starts. Split out of the shell orchestration file.
/// </summary>
public partial class MainShellViewModel
{
    private void OnTurnStateChanged(object? sender, string sessionId)
    {
        // Pin the controller for the duration of the turn / Teams run so LRU eviction cannot drop
        // its buffered streaming state when the user switches away and back.
        SyncSessionUiPin(sessionId);
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
            {
                UpdateDisplayedBusyState();
            }

            RequestRefreshSessionHistory();
        });
    }

    private void OnKnowledgeDataChanged()
    {
        _ = ComposerKnowledge.LoadForSessionAsync(_displayedSessionId);
        _ = ComposerHarness.LoadForSessionAsync(_displayedSessionId);
    }

    private void OnTaskListChanged(string sessionId)
    {
        // Deleting a session clears its tasks, which fires this notification. Refreshing here would
        // re-read (and, for a missing directory, re-create) the files being deleted right before
        // Directory.Delete runs, so the delete is muted for that window.
        if (_suppressTaskListRefresh)
        {
            return;
        }

        if (!string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            return;
        }

        Application.Current?.Dispatcher.InvokeAsync(() => _ = ComposerHarness.RefreshTasksAsync());
    }

    private async Task OnComposerModeChangedAsync(SessionAgentMode from, SessionAgentMode to)
    {
        if (from == SessionAgentMode.Debug && to != SessionAgentMode.Debug)
        {
            await DebugBar.AbandonActiveRunAsync().ConfigureAwait(true);
        }

        if (to == SessionAgentMode.Plan)
        {
            _planSurface.OnEnteredPlanMode();
        }

        // Mode guidance is frozen into the system prompt for the whole in-flight turn.
        // Cancel the current / queued work so the next send rebuilds Plan/Ask/Agent
        // instructions and tool catalogs instead of keeping the previous mode mid-loop.
        if (from != to
            && !string.IsNullOrWhiteSpace(_displayedSessionId)
            && (IsSessionRunning(_displayedSessionId)
                || _sessionTurns.TurnHost.HasQueuedTurns(_displayedSessionId)))
        {
            StopSession(_displayedSessionId);
            ShowShellToast(_loc["Harness_ModeSwitchStoppedTurn"], ShellToastKind.Info);
        }

        QuestionBar.RefreshFromActiveSession();
    }

    /// <summary>
    /// The user submitted an <c>ask_user</c> answer in the QuestionBar. Team asks resume the
    /// outer loop; Plan resumes AwaitClarify; other modes continue the conversation.
    /// </summary>
    private void OnUserQuestionAnswered(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (TeamsPageVm.TryGetPendingAsk(_displayedSessionId, out _))
        {
            _ = RunGuardedAsync(
                () => ResumeTeamAskFromQuestionBarAsync(text),
                "answer team question");
            return;
        }

        // If starting the turn fails (e.g. busy), SessionTurnCoordinator leaves the
        // pending question intact so the bar stays visible for a retry.
        _ = RunGuardedAsync(
            () => ChatPage.TrySubmitPlanInputAsync(text),
            "answer user question");
    }

    private async Task ResumeTeamAskFromQuestionBarAsync(string text)
    {
        var captureSessionId = _displayedSessionId;
        var captureUi = _activeUi;
        _userQuestions.Clear(captureSessionId);
        QuestionBar.RefreshFromActiveSession();

        // Anchor file cards to the latest user bubble that started / resumed this Teams turn.
        var resumeUser = captureUi.AppendLocalUserMessage(text);
        var turnAnchorId = resumeUser.Id;
        await PersistTeamChatMessageAsync(captureSessionId, resumeUser).ConfigureAwait(true);

        ShowShellToast(_loc["Teams_RunningToast"], ShellToastKind.Info);
        if (string.Equals(_displayedSessionId, captureSessionId, StringComparison.Ordinal))
        {
            SetComposerStatus("Teams · resume");
        }

        var runUi = CreateTeamChatProgress(captureSessionId, captureUi, turnAnchorId);
        RequestRefreshSessionHistory();
        try
        {
            var runTask = TeamsPageVm.ResumeTeamAskAsync(
                captureSessionId, text, openTrace: false, progress: runUi.Progress);
            SyncSessionUiPin(captureSessionId);
            UpdateDisplayedBusyState();
            RequestRefreshSessionHistory();

            var (ok, message, task) = await runTask.ConfigureAwait(true);
            await ApplyTeamRunOutcomeToChatAsync(
                    captureSessionId,
                    captureUi,
                    ok,
                    message,
                    task,
                    turnAnchorId,
                    runUi)
                .ConfigureAwait(true);
        }
        finally
        {
            SyncSessionUiPin(captureSessionId);
            if (string.Equals(_displayedSessionId, captureSessionId, StringComparison.Ordinal))
            {
                UpdateDisplayedBusyState();
                RefreshTeamComposerStatusForDisplayedSession();
            }

            RequestRefreshSessionHistory();
            NotifyCommandStatesChanged();
        }
    }

    private void OnTurnCompleted(object? sender, SessionTurnCompletedEventArgs e)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (string.Equals(e.SessionId, _displayedSessionId, StringComparison.Ordinal))
            {
                _session = e.Session;
                CurrentSessionTitle = _session.Title;
                UpdateDisplayedBusyState();
                _ = ComposerHarness.RefreshTasksAsync();
                DebugBar.RefreshFromActiveRun();
                PlanBar.RefreshFromActiveRun();
                QuestionBar.RefreshFromActiveSession();
                // The ring only updates from streaming pushes during a turn; recompute once here so
                // the settled value reflects the final history (and any compaction that ran).
                RefreshContextOccupancy();
            }

            // Cache the finished session so switching back re-reads only the display tail, but
            // never cache an empty result (a session with no messages must reload from disk).
            if (e.Session.Messages.Count > 0)
            {
                _sessionNavigation.UpdateCachedSession(e.Session);
            }
            else
            {
                _sessionNavigation.Invalidate(e.SessionId);
            }

            _sessionNavigation.InvalidateDisplayPage(e.SessionId);
            SyncSessionUiPin(e.SessionId);
            RequestRefreshSessionHistory();
            if (_sessionTurns.QueuedTurnPresenter.TryProcessNext(e, out var queueError))
            {
                if (string.Equals(e.SessionId, _displayedSessionId, StringComparison.Ordinal))
                {
                    UpdateDisplayedBusyState();
                    if (queueError is not null)
                    {
                        ShowShellToast(queueError, ShellToastKind.Error);
                    }
                }
            }

            NotifyCommandStatesChanged();
            PresentTurnFailureBanner(e);
        });
    }

    private void PresentTurnFailureBanner(SessionTurnCompletedEventArgs e)
    {
        if (e.Cancelled
            || e.IsAutoContinue
            || !string.Equals(e.SessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            return;
        }

        string? message = null;
        if (e.Error is not null && RecoverableException.IsModelConnectivityFailure(e.Error))
        {
            message = TurnFailureMessages.FormatModelCallFailure(e.Error);
        }
        else if (e.TimedOut)
        {
            message = _loc.Format("Shell_TurnTimedOut", _appSettings.AgentTurn.ResolveTurnTimeoutMinutes());
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var sessionId = e.SessionId;
        var input = e.UserInput;
        var images = e.ImageAttachments.ToArray();
        var computerUse = e.ComputerUseActive;
        ErrorBanner.Show(message, () => RetryFailedTurnAsync(sessionId, input, images, computerUse));
    }

    private Task RetryFailedTurnAsync(
        string sessionId,
        string input,
        IReadOnlyList<ImageAttachment> imageAttachments,
        bool computerUseActive)
    {
        if (!string.Equals(sessionId, _displayedSessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(_loc["Shell_ErrorResumeWrongSession"]);
        }

        if (_sessionTurns.IsRunning(sessionId))
        {
            throw new InvalidOperationException(_loc["Shell_ErrorResumeBusy"]);
        }

        var ui = _sessionTurns.GetOrCreateUi(sessionId, RequestScrollToBottom, RequestScrollToBottomImmediate);
        var error = _sessionTurns.TryStartTurn(
            sessionId,
            _session,
            input,
            imageAttachments.ToArray(),
            ui,
            computerUseActive: computerUseActive,
            appendUserMessage: false);
        if (error is not null)
        {
            throw new InvalidOperationException(error);
        }

        UpdateDisplayedBusyState();
        NotifyCommandStatesChanged();
        return Task.CompletedTask;
    }
}
