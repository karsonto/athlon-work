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
/// Teams chat interceptors: goal submit, run progress, ask-user, trace deep links.
/// Split from shell chrome so navigation/theme stay separate.
/// </summary>
public partial class MainShellViewModel
{
    /// <summary>Chat / shell entry: open Trace popup for the latest Team task of the active session.</summary>
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task OpenLatestTeamTraceAsync()
    {
        await TeamsPageVm.OpenLatestTraceAsync(_displayedSessionId).ConfigureAwait(true);
    }

    /// <summary>
    /// Chat Teams mode send interceptor. Returns true when the composer submit was handled as a
    /// Team Task (including validation failures that should not fall through to a normal turn).
    /// </summary>
    private async Task<bool> TrySubmitTeamsGoalFromChatAsync(string goal)
    {
        if (ComposerHarness.SelectedMode != Athlon.Agent.Core.Harness.SessionAgentMode.Teams)
        {
            return false;
        }

        if (!_appSettings.Teams.Enabled)
        {
            ShowShellToast(_loc["Teams_DisabledToast"], ShellToastKind.Error);
            return true;
        }

        var team = ComposerHarness.SelectedTeam;
        if (team is null)
        {
            await ComposerHarness.RefreshTeamsAsync().ConfigureAwait(true);
            team = ComposerHarness.SelectedTeam;
        }

        if (team is null)
        {
            ShowShellToast(_loc["Teams_NoTeamToast"], ShellToastKind.Error);
            return true;
        }

        if (_sessionTurns.IsRunning(_displayedSessionId))
        {
            ShowShellToast(_loc["AskUser_BusyCannotSubmit"], ShellToastKind.Error);
            return true;
        }

        // Drop any pending ask for this session so a new goal cannot race with ResumeTeamAsk.
        if (TeamsPageVm.TryGetPendingAsk(_displayedSessionId, out _))
        {
            TeamsPageVm.ClearPendingAsk(_displayedSessionId);
            TeamsPageVm.CancelActiveTeamRun(_displayedSessionId);
        }

        await EnsureDisplayedSessionReadyAsync().ConfigureAwait(true);
        // Capture session + UI so a mid-run switch cannot write the summary into another chat.
        var captureSessionId = _displayedSessionId;
        var captureUi = _activeUi;
        ShowShellToast(_loc["Teams_RunningToast"], ShellToastKind.Info);
        if (string.Equals(_displayedSessionId, captureSessionId, StringComparison.Ordinal))
        {
            SetComposerStatus($"Teams · {team.Name}");
        }

        var userMessage = captureUi.AppendLocalUserMessage(goal);
        var turnAnchorId = userMessage.Id;
        await PersistTeamChatMessageAsync(captureSessionId, userMessage).ConfigureAwait(true);

        var runUi = CreateTeamChatProgress(captureSessionId, captureUi, turnAnchorId);
        // Register CTS inside RunTeamGoal before first await — refresh Busy/sidebar after kickoff starts.
        RequestRefreshSessionHistory();

        try
        {
            // Run via orchestrator path without mutating Teams config page (no new Team / no list refresh).
            // Multiple sessions may run Teams concurrently; Busy is always derived from the displayed session.
            // Keep Trace in the chat preview bubble; open the full window only on click.
            var runTask = TeamsPageVm.RunTeamGoalAsync(
                captureSessionId,
                goal,
                team.Id,
                openTrace: false,
                progress: runUi.Progress);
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

        return true;
    }

    private TeamChatRunUiState CreateTeamChatProgress(
        string captureSessionId,
        SessionTurnUiController captureUi,
        string turnAnchorId)
    {
        var state = new TeamChatRunUiState();
        state.Progress = new Progress<Athlon.Agent.Core.Teams.TeamRunProgress>(step =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await ApplyTeamStepProgressToChatAsync(
                            captureSessionId,
                            captureUi,
                            turnAnchorId,
                            step,
                            state)
                        .ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    _logger.Warning("Failed to apply Team step progress to chat: {Error}", ex.Message);
                }
            });
        });
        return state;
    }

    private async Task ApplyTeamStepProgressToChatAsync(
        string captureSessionId,
        SessionTurnUiController captureUi,
        string turnAnchorId,
        Athlon.Agent.Core.Teams.TeamRunProgress step,
        TeamChatRunUiState runUi)
    {
        if (step.Kind == Athlon.Agent.Core.Teams.TeamRunProgressKind.TaskStarted)
        {
            runUi.Preview.TaskId = step.TaskId;
            runUi.Preview.Title = string.IsNullOrWhiteSpace(step.Title) ? "Teams" : step.Title;
            runUi.Preview.StatusLabel = string.IsNullOrWhiteSpace(step.StatusLabel) ? "Running" : step.StatusLabel;
            runUi.Preview.GoalPreview = step.ResponseText;
            var previewMarkdown = TeamChatArtifacts.FormatTracePreviewMarkdown(runUi.Preview);
            var previewMessage = captureUi.AppendLocalAssistantMessage(previewMarkdown);
            runUi.PreviewMessageId = previewMessage.Id;
            await PersistTeamChatMessageAsync(captureSessionId, previewMessage).ConfigureAwait(true);
            return;
        }

        runUi.Preview.TaskId = string.IsNullOrWhiteSpace(runUi.Preview.TaskId) ? step.TaskId : runUi.Preview.TaskId;
        if (!string.IsNullOrWhiteSpace(step.Title)
            && string.Equals(runUi.Preview.Title, "Teams", StringComparison.Ordinal))
        {
            runUi.Preview.Title = step.Title;
        }

        runUi.Preview.StatusLabel = string.IsNullOrWhiteSpace(step.StatusLabel)
            ? step.Kind.ToString()
            : step.StatusLabel;
        runUi.Preview.RememberLine(TeamChatArtifacts.FormatRecentProgressLine(step));

        if (!string.IsNullOrWhiteSpace(runUi.PreviewMessageId))
        {
            var previewMarkdown = TeamChatArtifacts.FormatTracePreviewMarkdown(runUi.Preview);
            var updated = captureUi.UpdateLocalAssistantMessage(runUi.PreviewMessageId, previewMarkdown);
            if (updated is not null)
            {
                await PersistTeamChatMessageAsync(captureSessionId, updated, upsert: true).ConfigureAwait(true);
            }
        }
        else
        {
            var previewMarkdown = TeamChatArtifacts.FormatTracePreviewMarkdown(runUi.Preview);
            var previewMessage = captureUi.AppendLocalAssistantMessage(previewMarkdown);
            runUi.PreviewMessageId = previewMessage.Id;
            await PersistTeamChatMessageAsync(captureSessionId, previewMessage).ConfigureAwait(true);
        }

        // Keep step narrative bubbles so Chat still shows Worker/Leader outputs without opening Trace.
        var stepMarkdown = TeamChatArtifacts.FormatStepMarkdown(step);
        var assistantMessage = captureUi.AppendLocalAssistantMessage(stepMarkdown);
        await PersistTeamChatMessageAsync(captureSessionId, assistantMessage).ConfigureAwait(true);

        await PublishTeamFilesChangedAsync(
                captureSessionId,
                captureUi,
                turnAnchorId,
                step.RootSessionId,
                step.TaskId,
                seal: false)
            .ConfigureAwait(true);
    }

    private async Task PublishTeamFilesChangedAsync(
        string captureSessionId,
        SessionTurnUiController captureUi,
        string? turnAnchorId,
        string rootSessionId,
        string taskId,
        bool seal)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return;
        }

        var task = await TeamsPageVm
            .GetTaskSnapshotAsync(rootSessionId, taskId)
            .ConfigureAwait(true);
        if (task is null)
        {
            return;
        }

        var files = TeamsPageVm.CollectChatFiles(task);
        if (files.Count == 0 && !seal)
        {
            return;
        }

        FillMissingWriteDiffsFromWorkspace(files);
        // Keep file cards on the captured UI even when the user switched away mid-run.
        captureUi.PublishLocalFilesChanged(turnAnchorId, files, upsert: !seal);
    }

    private async Task ApplyTeamRunOutcomeToChatAsync(
        string captureSessionId,
        SessionTurnUiController captureUi,
        bool ok,
        string message,
        Athlon.Agent.Core.Teams.TeamTask? task,
        string? turnAnchorId = null,
        TeamChatRunUiState? runUi = null)
    {
        string summaryMarkdown;
        string previewStatus;
        if (string.Equals(message, "cancelled", StringComparison.OrdinalIgnoreCase)
            || task?.Status == Athlon.Agent.Core.Teams.TeamTaskStatus.Cancelled)
        {
            summaryMarkdown = FormatTeamsChatSummary(
                _loc["Teams_CancelledReason"],
                task?.TaskId,
                failed: true);
            previewStatus = "Cancelled";
            ShowShellToast(_loc["Teams_CancelledToast"], ShellToastKind.Info);
        }
        else if (task?.Status == Athlon.Agent.Core.Teams.TeamTaskStatus.AwaitingHuman)
        {
            PushTeamAskUserQuestion(captureSessionId, task);
            summaryMarkdown = FormatTeamsChatSummary(
                _loc.Format("Teams_AwaitingHumanSummary", task.PendingHumanQuestion ?? message),
                task.TaskId,
                failed: false);
            previewStatus = "Awaiting human";
            ShowShellToast(_loc["Teams_AwaitingHumanToast"], ShellToastKind.Info);
        }
        else if (ok && task is not null)
        {
            var resultText = ResolveTeamsFinalResultText(task, message);
            // Steps already streamed full Worker/Leader replies; keep final bubble focused.
            var finalBody = string.IsNullOrWhiteSpace(resultText)
                ? "Teams run finished. See steps above for details."
                : resultText;
            summaryMarkdown = FormatTeamsChatSummary(finalBody, task.TaskId, failed: false);
            previewStatus = task.Status.ToString();
            ShowShellToast(
                _loc.Format("Teams_CompletedToast", task.Status.ToString()),
                ShellToastKind.Success);
        }
        else
        {
            var failText = !string.IsNullOrWhiteSpace(task?.Error)
                ? task!.Error!
                : message;
            summaryMarkdown = FormatTeamsChatSummary(failText, task?.TaskId, failed: true);
            previewStatus = "Failed";
            ShowShellToast(
                _loc.Format("Teams_FailedToast", failText),
                ShellToastKind.Error);
        }

        if (runUi is not null && !string.IsNullOrWhiteSpace(runUi.PreviewMessageId))
        {
            if (task is not null)
            {
                runUi.Preview.TaskId = task.TaskId;
                if (!string.IsNullOrWhiteSpace(task.TeamId)
                    && string.Equals(runUi.Preview.Title, "Teams", StringComparison.Ordinal))
                {
                    runUi.Preview.Title = task.TeamId;
                }
            }

            runUi.Preview.StatusLabel = previewStatus;
            var previewMarkdown = TeamChatArtifacts.FormatTracePreviewMarkdown(runUi.Preview);
            var updatedPreview = captureUi.UpdateLocalAssistantMessage(runUi.PreviewMessageId, previewMarkdown);
            if (updatedPreview is not null)
            {
                await PersistTeamChatMessageAsync(captureSessionId, updatedPreview, upsert: true)
                    .ConfigureAwait(true);
            }
        }

        var assistantMessage = captureUi.AppendLocalAssistantMessage(summaryMarkdown);
        await PersistTeamChatMessageAsync(captureSessionId, assistantMessage).ConfigureAwait(true);
        if (string.Equals(_displayedSessionId, captureSessionId, StringComparison.Ordinal))
        {
            QuestionBar.RefreshFromActiveSession();
        }

        if (task is not null && !string.IsNullOrWhiteSpace(turnAnchorId))
        {
            await PublishTeamFilesChangedAsync(
                    captureSessionId,
                    captureUi,
                    turnAnchorId,
                    task.RootSessionId,
                    task.TaskId,
                    seal: true)
                .ConfigureAwait(true);
        }
    }

    private async Task PersistTeamChatMessageAsync(
        string sessionId,
        ChatMessage message,
        bool upsert = false)
    {
        // Event log is truth; Messages is the projection cache. upsert vs append is handled by
        // CommitMessageAsync (same id → single-node replace).
        try
        {
            if (string.Equals(_displayedSessionId, sessionId, StringComparison.Ordinal))
            {
                _session = await _sessionSurface.CommitMessageAsync(_session, message).ConfigureAwait(true);
                _runtime.UpdateSession(_session);
            }
            else if (_runtime.TryGetEntry(sessionId, out var entry) && entry.Session is not null)
            {
                var committed = await _sessionSurface.CommitMessageAsync(entry.Session, message)
                    .ConfigureAwait(true);
                _runtime.UpdateSession(committed);
            }
            else
            {
                var shell = AgentSession.Create().WithTitle("Teams");
                // Commit synthesizes from empty then appends; use real session id.
                shell = shell with { Id = sessionId };
                _ = await _sessionSurface.CommitMessageAsync(shell, message).ConfigureAwait(true);
            }

            // Display materialization only.
            await _runtime.UpsertAsync(sessionId, message).ConfigureAwait(true);
            RequestRefreshSessionHistory();
        }
        catch (Exception ex)
        {
            _logger.Warning("Failed to persist Teams chat message for {SessionId}: {Error}", sessionId, ex.Message);
        }
    }

    private sealed class TeamChatRunUiState
    {
        public IProgress<Athlon.Agent.Core.Teams.TeamRunProgress> Progress { get; set; } =
            new Progress<Athlon.Agent.Core.Teams.TeamRunProgress>(_ => { });

        public string? PreviewMessageId { get; set; }

        public TeamTracePreviewState Preview { get; } = new();
    }

    private void SyncSessionUiPin(string sessionId)
    {
        var pinned = IsSessionRunning(sessionId);
        _uiCache.SetPinned(sessionId, pinned);
        WorkspacePane.SetSessionPinned(sessionId, pinned);
    }

    private void RefreshTeamComposerStatusForDisplayedSession()
    {
        if (TeamsPageVm.IsTeamRunActive(_displayedSessionId))
        {
            SetComposerStatus("Teams · running");
            return;
        }

        if (!StatusFeedback.IsComposerStatusVisible
            || StatusFeedback.ComposerStatusText.StartsWith("Teams ·", StringComparison.Ordinal))
        {
            SetComposerStatus(null);
        }
    }

    /// <summary>Re-surfaces a Team question (or an interrupted Team run) persisted before an app restart.</summary>
    private async Task RestoreTeamPendingAskAsync(string sessionId)
    {
        var task = await TeamsPageVm.RestorePendingAskAsync(sessionId).ConfigureAwait(true);
        if (task is null || !string.Equals(_displayedSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        PushTeamAskUserQuestion(sessionId, task);
        QuestionBar.RefreshFromActiveSession();
    }

    private void PushTeamAskUserQuestion(string sessionId, Athlon.Agent.Core.Teams.TeamTask task)
    {
        var prompt = string.IsNullOrWhiteSpace(task.PendingHumanQuestion)
            ? "Team needs your input."
            : task.PendingHumanQuestion!;
        _userQuestions.SetPending(
            sessionId,
            new Athlon.Agent.Core.Plan.UserQuestion
            {
                RequestId = "team_" + task.TaskId,
                AllowFreeText = true,
                Questions =
                [
                    new Athlon.Agent.Core.Plan.UserQuestionItem
                    {
                        Id = "q1",
                        Prompt = prompt,
                        AllowMultiple = false,
                        Options = []
                    }
                ]
            });
    }

    private string FormatTeamsChatSummary(string body, string? taskId, bool failed)
    {
        var text = string.IsNullOrWhiteSpace(body) ? "(empty)" : body.Trim();
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return failed
                ? _loc.Format("Teams_ChatSummaryFailNoTrace", text)
                : text;
        }

        return failed
            ? _loc.Format("Teams_ChatSummaryFail", text, taskId)
            : _loc.Format("Teams_ChatSummaryOk", text, taskId);
    }

    private static string ResolveTeamsFinalResultText(Athlon.Agent.Core.Teams.TeamTask task, string fallback)
    {
        if (task.Status == Athlon.Agent.Core.Teams.TeamTaskStatus.Succeeded
            && !string.IsNullOrWhiteSpace(task.FinalResult))
        {
            return task.FinalResult!;
        }

        if (!string.IsNullOrWhiteSpace(fallback)
            && !string.Equals(fallback, "Succeeded", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fallback, "Running", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fallback, "AwaitingHuman", StringComparison.OrdinalIgnoreCase))
        {
            return fallback;
        }

        return string.IsNullOrWhiteSpace(task.Error) ? fallback : task.Error!;
    }

    private async void OnTeamTraceLinkRequested(object? sender, string uri)
    {
        try
        {
            if (!TryParseTeamTraceDeepLink(uri, out var taskId))
            {
                ShowShellToast(_loc["Teams_NoTeamToast"], ShellToastKind.Error);
                return;
            }

            await TeamsPageVm.OpenTraceByTaskIdAsync(_displayedSessionId, taskId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowShellToast(ex.Message, ShellToastKind.Error);
        }
    }

    private static bool TryParseTeamTraceDeepLink(string? uri, out string taskId)
    {
        taskId = "";
        if (string.IsNullOrWhiteSpace(uri)
            || !uri.StartsWith("athlon://team-trace", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // athlon://team-trace?taskId=tm_xxx  or athlon://team-trace/tm_xxx
        var queryIndex = uri.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex >= 0)
        {
            var query = uri[(queryIndex + 1)..];
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2
                    && string.Equals(kv[0], "taskId", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(kv[1]))
                {
                    taskId = Uri.UnescapeDataString(kv[1]);
                    return true;
                }
            }
        }

        var path = uri["athlon://team-trace".Length..].TrimStart('/', '?');
        if (!string.IsNullOrWhiteSpace(path) && !path.Contains('=', StringComparison.Ordinal))
        {
            taskId = Uri.UnescapeDataString(path);
            return true;
        }

        return false;
    }
}

