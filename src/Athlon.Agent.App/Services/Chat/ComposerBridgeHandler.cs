using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Harness;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Connects the React Composer UI to <see cref="MainShellViewModel"/> /
/// <see cref="ChatPageViewModel"/> via <see cref="WebBridgeDispatcher"/>.
/// C# remains the single source of truth; state patches are pushed coalesced on the UI dispatcher.
/// </summary>
public sealed class ComposerBridgeHandler : IDisposable
{
    private readonly IReactShellHost _view;
    private readonly IChatTimelineSurface _timeline;
    private readonly IComposerBridgeHost _shell;
    private readonly BridgeStatePusher _pusher;

    private long _composerTextVersion;
    private bool _suppressTextEcho;
    private string? _ignoreSetTextExact;
    private bool _disposed;

    private ContextMenu? _cachedRunOnMenu;
    private ContextMenu? _cachedToolAccessMenu;
    private ContextMenu? _openNativeMenu;

    public ComposerBridgeHandler(IReactShellHost view, IChatTimelineSurface timeline, IComposerBridgeHost shell)
    {
        _view = view;
        _timeline = timeline;
        _shell = shell;
        _pusher = new BridgeStatePusher(
            "composer",
            json => _view.PostRawJsonAsync(json),
            () => _view.IsShellInitialized,
            BuildStateSnapshot,
            view.Dispatcher);

        RegisterMethods(_view.Bridge);
        SubscribeHostEvents();

        if (_view.IsShellInitialized)
        {
            SchedulePushState();
        }
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync(WebBridgeMethods.Composer.GetState, _ => BuildStateSnapshot());

        bridge.RegisterSync(WebBridgeMethods.Composer.SetText, parameters =>
        {
            var text = GetString(parameters, "text") ?? string.Empty;

            // Drop delayed setText echoes of the just-sent draft so they cannot
            // resurrect composer text after SendAsync cleared it.
            if (_ignoreSetTextExact is not null
                && string.Equals(text, _ignoreSetTextExact, StringComparison.Ordinal))
            {
                return new { ok = true, ignored = true };
            }

            _ignoreSetTextExact = null;
            _suppressTextEcho = true;
            try
            {
                _shell.ChatPage.ComposerText = text;
            }
            finally
            {
                _suppressTextEcho = false;
            }

            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.Send, async parameters =>
        {
            var text = GetString(parameters, "text");
            _ignoreSetTextExact = text ?? _shell.ChatPage.ComposerText ?? string.Empty;
            if (text is not null)
            {
                _suppressTextEcho = true;
                try
                {
                    _shell.ChatPage.ComposerText = text;
                }
                finally
                {
                    _suppressTextEcho = false;
                }
            }

            if (await _shell.ChatPage.TryExecuteSlashCommandAsync().ConfigureAwait(true))
            {
                // Slash handlers may leave residual text; only force-clear the exact sent draft.
                EnsureComposerClearedAfterSend();
                SchedulePushState();
                return new { sent = true, slash = true };
            }

            if (_shell.ChatPage.SendCommand.CanExecute(null))
            {
                await _shell.ChatPage.SendCommand.ExecuteAsync(null).ConfigureAwait(true);
                EnsureComposerClearedAfterSend();
                SchedulePushState();
                return new { sent = true };
            }

            _ignoreSetTextExact = null;
            return new { sent = false };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.Stop, _ =>
        {
            if (_shell.ChatPage.StopCommand.CanExecute(null))
            {
                _shell.ChatPage.StopCommand.Execute(null);
            }

            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.Complete, parameters =>
        {
            var text = GetString(parameters, "text") ?? string.Empty;
            var caret = GetInt(parameters, "caretIndex") ?? text.Length;
            _suppressTextEcho = true;
            try
            {
                _shell.ChatPage.ComposerText = text;
            }
            finally
            {
                _suppressTextEcho = false;
            }

            _shell.ChatPage.UpdateComposerCompletion(text, caret);
            var items = _shell.ChatPage.AtCompletionItems.Select(item => new
            {
                kind = item.Kind.ToString().ToLowerInvariant(),
                displayText = item.PrimaryText,
                detail = item.SecondaryText,
                insertText = item.InsertText,
                badge = item.Kind.ToString()
            }).ToArray();

            return new
            {
                isOpen = _shell.ChatPage.IsAtCompletionOpen,
                selectedIndex = _shell.ChatPage.SelectedAtCompletionIndex,
                items
            };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.AcceptCompletion, parameters =>
        {
            var text = GetString(parameters, "text") ?? string.Empty;
            var caret = GetInt(parameters, "caretIndex") ?? text.Length;
            var index = GetInt(parameters, "index");

            _suppressTextEcho = true;
            try
            {
                _shell.ChatPage.ComposerText = text;
            }
            finally
            {
                _suppressTextEcho = false;
            }

            if (index.HasValue && index.Value >= 0 && index.Value < _shell.ChatPage.AtCompletionItems.Count)
            {
                _shell.ChatPage.SelectedAtCompletionIndex = index.Value;
            }

            var accepted = _shell.ChatPage.TryAcceptAtCompletion(caret, out var newCaret);
            if (accepted)
            {
                _composerTextVersion++;
                SchedulePushState();
            }

            return new
            {
                accepted,
                text = _shell.ChatPage.ComposerText,
                caretIndex = newCaret
            };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.CloseCompletion, _ =>
        {
            _shell.ChatPage.CloseAtCompletion();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.SelectAttachments, async _ =>
        {
            if (_shell.ChatPage.SelectAttachmentsCommand.CanExecute(null))
            {
                await _shell.ChatPage.SelectAttachmentsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.RemoveImage, parameters =>
        {
            var index = GetInt(parameters, "index");
            var fileName = GetString(parameters, "fileName");
            PendingImageAttachmentViewModel? item = null;
            if (index.HasValue && index.Value >= 0 && index.Value < _shell.ChatPage.PendingImageAttachments.Count)
            {
                item = _shell.ChatPage.PendingImageAttachments[index.Value];
            }
            else if (!string.IsNullOrWhiteSpace(fileName))
            {
                item = _shell.ChatPage.PendingImageAttachments.FirstOrDefault(x =>
                    string.Equals(x.FileName, fileName, StringComparison.Ordinal));
            }

            if (item is not null && _shell.ChatPage.RemovePendingImageCommand.CanExecute(item))
            {
                _shell.ChatPage.RemovePendingImageCommand.Execute(item);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.RemoveDocument, parameters =>
        {
            var filePath = GetString(parameters, "filePath");
            var item = _shell.ChatPage.PendingDocumentAttachments.FirstOrDefault(x =>
                string.Equals(x.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (item is not null && _shell.ChatPage.RemovePendingDocumentCommand.CanExecute(item))
            {
                _shell.ChatPage.RemovePendingDocumentCommand.Execute(item);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.PasteImageBase64, async parameters =>
        {
            var base64 = GetString(parameters, "base64");
            var mimeType = GetString(parameters, "mimeType") ?? "image/png";
            var fileName = GetString(parameters, "fileName");
            if (string.IsNullOrWhiteSpace(base64))
            {
                return new { added = false };
            }

            var bytes = Convert.FromBase64String(base64);
            var ext = mimeType switch
            {
                "image/jpeg" => ".jpg",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                _ => ".png"
            };
            var safeName = string.IsNullOrWhiteSpace(fileName)
                ? $"pasted-{DateTime.UtcNow:yyyyMMddHHmmssfff}{ext}"
                : Path.GetFileName(fileName);
            var tempPath = Path.Combine(Path.GetTempPath(), "athlon-pasted-" + Guid.NewGuid().ToString("N")[..8] + "-" + safeName);
            await File.WriteAllBytesAsync(tempPath, bytes).ConfigureAwait(true);
            await _shell.AddPendingFromFilePathsAsync([tempPath]).ConfigureAwait(true);
            SchedulePushState();
            return new { added = true };
        });

        bridge.Register(WebBridgeMethods.Composer.DropFiles, async (_, additionalObjects) =>
        {
            var paths = new List<string>();
            if (additionalObjects is not null)
            {
                foreach (var obj in additionalObjects)
                {
                    if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                    {
                        paths.Add(file.Path);
                    }
                }
            }

            if (paths.Count > 0)
            {
                await _shell.AddPendingFromFilePathsAsync(paths).ConfigureAwait(true);
                SchedulePushState();
            }

            return new { addedCount = paths.Count };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.ToggleKnowledge, parameters =>
        {
            var moduleId = GetString(parameters, "id");
            var item = _shell.ComposerKnowledge.Modules.FirstOrDefault(m =>
                string.Equals(m.ModuleId, moduleId, StringComparison.Ordinal));
            if (item is not null)
            {
                item.IsSelected = !item.IsSelected;
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.SelectMode, async parameters =>
        {
            var rawMode = GetString(parameters, "mode");
            if (!string.IsNullOrWhiteSpace(rawMode)
                && Enum.TryParse<SessionAgentMode>(rawMode, ignoreCase: true, out var mode)
                && _shell.ComposerHarness.SelectModeCommand.CanExecute(mode))
            {
                await _shell.ComposerHarness.SelectModeCommand.ExecuteAsync(mode).ConfigureAwait(true);
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.SetReasoningEffort, async parameters =>
        {
            var effort = GetString(parameters, "effort");
            if (string.IsNullOrWhiteSpace(effort))
            {
                return new { ok = false, error = "missing effort" };
            }

            _shell.Settings.Settings.Model.ReasoningEffort =
                Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper.Normalize(effort);
            if (_shell.Settings.SaveSettingsCommand.CanExecute(null))
            {
                await _shell.Settings.SaveSettingsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.SelectTeam, parameters =>
        {
            var teamId = GetString(parameters, "teamId");
            var team = _shell.ComposerHarness.AvailableTeams.FirstOrDefault(t =>
                string.Equals(t.Id, teamId, StringComparison.OrdinalIgnoreCase));
            if (team is not null)
            {
                _shell.ComposerHarness.SelectedTeam = team;
                SchedulePushState();
            }

            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.CompactContext, _ =>
        {
            if (_shell.ContextOccupancy.CompactCommand?.CanExecute(null) == true)
            {
                _shell.ContextOccupancy.CompactCommand.Execute(null);
            }

            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.ClearContext, async _ =>
        {
            if (_shell.ClearContextCommand.CanExecute(null))
            {
                await _shell.ClearContextCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.DeleteTaskPlan, async _ =>
        {
            if (_shell.ComposerHarness.DeleteTaskPlanCommand.CanExecute(null))
            {
                await _shell.ComposerHarness.DeleteTaskPlanCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        // Prefer native WPF ContextMenus so nested SSH items and PackIcon headers render correctly.
        // Absolute (x,y) are CSS px relative to the WebView top-left.
        bridge.RegisterSync(WebBridgeMethods.Composer.OpenRunOnMenu, parameters =>
        {
            var menu = _shell.BuildRunOnMenu();
            OpenNativeContextMenu(menu, parameters);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.OpenToolAccessMenu, parameters =>
        {
            var menu = _shell.BuildToolAccessMenu();
            OpenNativeContextMenu(menu, parameters);
            SchedulePushState();
            return new { ok = true };
        });

        // Kept for tests / fallbacks; labels are extracted from Header visual trees.
        bridge.RegisterSync(WebBridgeMethods.Composer.GetRunOnMenu, _ =>
        {
            _cachedRunOnMenu = _shell.BuildRunOnMenu();
            return new { items = SerializeContextMenu(_cachedRunOnMenu) };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.InvokeRunOnItem, parameters =>
        {
            var index = GetInt(parameters, "index") ?? -1;
            InvokeMenuItem(_cachedRunOnMenu, index);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.GetToolAccessMenu, _ =>
        {
            _cachedToolAccessMenu = _shell.BuildToolAccessMenu();
            return new { items = SerializeContextMenu(_cachedToolAccessMenu) };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.InvokeToolAccessItem, parameters =>
        {
            var index = GetInt(parameters, "index") ?? -1;
            InvokeMenuItem(_cachedToolAccessMenu, index);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.SpeechStart, async _ =>
        {
            await _shell.ChatPage.StartSpeechInputAsync().ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.SpeechStop, async _ =>
        {
            await _shell.ChatPage.StopSpeechInputAsync().ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.DebugAction, parameters =>
        {
            var action = GetString(parameters, "action");
            var bar = _shell.DebugBar;
            switch (action)
            {
                case "reproduced" when bar.MarkReproducedCommand.CanExecute(null):
                    bar.MarkReproducedCommand.Execute(null);
                    break;
                case "startFix" when bar.StartFixCommand.CanExecute(null):
                    bar.StartFixCommand.Execute(null);
                    break;
                case "reanalyze" when bar.ReanalyzeCommand.CanExecute(null):
                    bar.ReanalyzeCommand.Execute(null);
                    break;
                case "fixed" when bar.MarkFixedCommand.CanExecute(null):
                    bar.MarkFixedCommand.Execute(null);
                    break;
                case "notFixed" when bar.MarkNotFixedCommand.CanExecute(null):
                    bar.MarkNotFixedCommand.Execute(null);
                    break;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Composer.PlanAction, async parameters =>
        {
            var action = GetString(parameters, "action");
            if (action == "build" && _shell.PlanBar.BuildCommand.CanExecute(null))
            {
                await _shell.PlanBar.BuildCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
            else if (action == "revise")
            {
                _shell.PlanBar.EnterReviseMode();
            }
            else if (action == "cancelRevise")
            {
                _shell.PlanBar.CancelReviseMode();
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.QuestionSubmit, parameters =>
        {
            Dictionary<string, string[]>? selections = null;
            if (parameters.HasValue && parameters.Value.TryGetProperty("selections", out var selectionsEl)
                && selectionsEl.ValueKind == JsonValueKind.Object)
            {
                selections = new Dictionary<string, string[]>(StringComparer.Ordinal);
                foreach (var prop in selectionsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    selections[prop.Name] = prop.Value.EnumerateArray()
                        .Select(x => x.GetString())
                        .Where(x => !string.IsNullOrEmpty(x))
                        .Cast<string>()
                        .ToArray();
                }
            }

            ApplyQuestionSubmit(selections, GetString(parameters, "freeText"));
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.QuestionCancel, _ =>
        {
            if (_shell.QuestionBar.CancelCommand.CanExecute(null))
            {
                _shell.QuestionBar.CancelCommand.Execute(null);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.QueueRemove, parameters =>
        {
            var queueId = GetString(parameters, "queueId");
            var item = _shell.QueuedTurns.FirstOrDefault(q =>
                string.Equals(q.QueueId, queueId, StringComparison.Ordinal));
            if (item is not null && _shell.ChatPage.RemoveQueuedTurnCommand.CanExecute(item))
            {
                _shell.ChatPage.RemoveQueuedTurnCommand.Execute(item);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Composer.QueueSave, parameters =>
        {
            var queueId = GetString(parameters, "queueId");
            var text = GetString(parameters, "text") ?? string.Empty;
            var item = _shell.QueuedTurns.FirstOrDefault(q =>
                string.Equals(q.QueueId, queueId, StringComparison.Ordinal));
            if (item is not null)
            {
                if (!item.IsEditing && _shell.ChatPage.BeginEditQueuedTurnCommand.CanExecute(item))
                {
                    _shell.ChatPage.BeginEditQueuedTurnCommand.Execute(item);
                }

                item.DraftText = text;
                if (_shell.ChatPage.SaveQueuedTurnCommand.CanExecute(item))
                {
                    _shell.ChatPage.SaveQueuedTurnCommand.Execute(item);
                }
            }

            SchedulePushState();
            return new { ok = true };
        });
    }

    private void ApplyQuestionSubmit(
        IReadOnlyDictionary<string, string[]>? selections,
        string? freeText)
    {
        var bar = _shell.QuestionBar;
        if (selections is not null)
        {
            foreach (var item in bar.Items)
            {
                var selectedSet = selections.TryGetValue(item.Id, out var ids)
                    ? new HashSet<string>(ids, StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);

                foreach (var opt in item.Options)
                {
                    opt.IsSelected = selectedSet.Contains(opt.Id);
                }
            }
        }

        bar.FreeText = freeText ?? string.Empty;
        if (bar.SubmitCommand.CanExecute(null))
        {
            bar.SubmitCommand.Execute(null);
        }

        SchedulePushState();
    }

    private void SubscribeHostEvents()
    {
        _view.ShellReady += OnShellReady;
        _timeline.PlanClarifySubmitRequested += OnPlanClarifySubmitRequested;
        _shell.PropertyChanged += OnShellPropertyChanged;
        _shell.ChatPage.PropertyChanged += OnChatPagePropertyChanged;
        _shell.ChatPage.FocusComposerRequested += OnFocusComposerRequested;
        _shell.StatusFeedback.PropertyChanged += OnSubPropertyChanged;
        _shell.ErrorBanner.PropertyChanged += OnSubPropertyChanged;
        _shell.ComposerHarness.PropertyChanged += OnSubPropertyChanged;
        _shell.ComposerKnowledge.PropertyChanged += OnSubPropertyChanged;
        _shell.ContextOccupancy.PropertyChanged += OnSubPropertyChanged;
        _shell.DebugBar.PropertyChanged += OnSubPropertyChanged;
        _shell.PlanBar.PropertyChanged += OnSubPropertyChanged;
        _shell.QuestionBar.PropertyChanged += OnSubPropertyChanged;

        _shell.ChatPage.PendingImageAttachments.CollectionChanged += OnCollectionChanged;
        _shell.ChatPage.PendingDocumentAttachments.CollectionChanged += OnCollectionChanged;
        _shell.ComposerHarness.Tasks.CollectionChanged += OnCollectionChanged;
        _shell.ComposerHarness.AvailableTeams.CollectionChanged += OnCollectionChanged;
        _shell.ComposerKnowledge.Modules.CollectionChanged += OnCollectionChanged;
        _shell.QuestionBar.Items.CollectionChanged += OnCollectionChanged;
        _shell.QueuedTurns.CollectionChanged += OnCollectionChanged;
    }

    private void OnPlanClarifySubmitRequested(object? sender, PlanClarifySubmitEventArgs e) =>
        ApplyQuestionSubmit(e.Answers, e.Notes);

    private void OnShellReady(object? sender, EventArgs e) => SchedulePushState();

    private void OnFocusComposerRequested(object? sender, EventArgs e)
    {
        // Give the WebView2 Win32 keyboard focus first: the request often originates from a native
        // WPF control (the workspace Computer Use switch). Without this the page-side editor.focus()
        // moves the caret inside the DOM while keystrokes keep going to the WPF button.
        _view.FocusShell();
        _ = _view.PostHostEventAsync(WebBridgeMethods.HostEvents.ComposerFocus);
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IComposerBridgeHost.QueuedTurns))
        {
            _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
            _shell.QueuedTurns.CollectionChanged += OnCollectionChanged;
        }

        SchedulePushState();
    }

    private void OnChatPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatPageViewModel.ComposerText))
        {
            if (_suppressTextEcho)
            {
                return;
            }

            _composerTextVersion++;
        }

        SchedulePushState();
    }

    private void OnSubPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePushState();

    /// <summary>
    /// After a send, make sure the draft cannot linger in the React composer. Clears when the box
    /// still holds the exact sent text (failed early-return paths), and always bumps the text
    /// version once empty so the web view's optimistic clear receives an authoritative ack.
    /// </summary>
    private void EnsureComposerClearedAfterSend()
    {
        var current = _shell.ChatPage.ComposerText ?? string.Empty;
        if (_ignoreSetTextExact is not null
            && string.Equals(current, _ignoreSetTextExact, StringComparison.Ordinal)
            && current.Length > 0)
        {
            _shell.ChatPage.ComposerText = string.Empty;
            return;
        }

        if (string.IsNullOrEmpty(current))
        {
            _composerTextVersion++;
        }
    }

    public void SchedulePushState() => _pusher.Schedule();

    public object BuildStateSnapshot()
    {
        var chat = _shell.ChatPage;
        var harness = _shell.ComposerHarness;
        var knowledge = _shell.ComposerKnowledge;
        var meter = _shell.ContextOccupancy;
        var debugBar = _shell.DebugBar;
        var planBar = _shell.PlanBar;
        var questionBar = _shell.QuestionBar;

        return new
        {
            enabled = true,
            sessionId = _shell.DisplayedSessionId ?? string.Empty,
            currentSessionTitle = _shell.CurrentSessionTitle ?? string.Empty,
            localModelStatus = _shell.Sidebar.LocalModelStatus ?? string.Empty,
            modelName = _shell.Settings.Settings.Model.ModelName ?? string.Empty,
            reasoningEffort = Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper.Normalize(
                _shell.Settings.Settings.Model.ReasoningEffort),
            sessionUsageLine = _shell.SessionUsageLine ?? string.Empty,
            logsPath = _shell.LogsPath ?? string.Empty,
            hasChatMessages = _shell.HasChatMessages,
            isLoadingSession = _shell.IsLoadingSession,
            welcomeTitle = _shell.ChatWelcomeTitle,
            welcomeDescription = _shell.ChatWelcomeDescription,
            placeholder = Strings.Get("Chat_ComposerPlaceholder"),
            composerText = chat.ComposerText ?? string.Empty,
            composerTextVersion = _composerTextVersion,
            statusText = _shell.StatusFeedback.ComposerStatusText ?? string.Empty,
            isStatusVisible = _shell.StatusFeedback.IsComposerStatusVisible,
            runOnDisplayName = _shell.RunOnDisplayName ?? string.Empty,
            toolAccessDisplayName = _shell.ToolAccessDisplayName ?? string.Empty,
            selectedMode = harness.SelectedMode.ToString(),
            modeTooltip = harness.HarnessButtonToolTip ?? string.Empty,
            availableTeams = harness.AvailableTeams.Select(t => new
            {
                id = t.Id,
                name = t.Name,
                description = t.Description
            }).ToArray(),
            selectedTeamId = harness.SelectedTeam?.Id,
            tasks = harness.Tasks.Select(task => new
            {
                id = task.Id,
                title = task.Content,
                status = task.Status
            }).ToArray(),
            showTaskPanel = harness.ShowTaskPanel,
            isReadingAttachments = chat.IsReadingAttachments,
            isCompacting = _shell.IsCompacting,
            isBusy = _shell.IsBusy,
            isStopVisible = _shell.IsComposerStopVisible,
            isSpeechListening = chat.IsSpeechListening,
            isSpeechAvailable = chat.IsSpeechInputAvailable,
            sendButtonTooltip = chat.SendButtonToolTip ?? string.Empty,
            canSend = chat.SendCommand.CanExecute(null),
            pendingImages = chat.PendingImageAttachments.Select((img, idx) => new
            {
                id = idx.ToString(),
                index = idx,
                fileName = img.FileName,
                dataUrl = ToImageDataUrl(img.Attachment)
            }).ToArray(),
            pendingDocuments = chat.PendingDocumentAttachments.Select(doc => new
            {
                filePath = doc.FilePath,
                fileName = doc.FileName,
                extension = Path.GetExtension(doc.FileName).TrimStart('.').ToUpperInvariant()
            }).ToArray(),
            knowledgeCollections = knowledge.Modules.Select(mod => new
            {
                id = mod.ModuleId,
                name = mod.Name,
                selected = mod.IsSelected,
                metaText = mod.MetaText
            }).ToArray(),
            queuedTurns = _shell.QueuedTurns.Select(q => new
            {
                queueId = q.QueueId,
                text = q.TextContent,
                imageCount = q.ImageCount,
                images = q.Images.Select((img, idx) => new
                {
                    id = idx.ToString(),
                    fileName = img.FileName,
                    dataUrl = ToImageDataUrl(img)
                }).ToArray()
            }).ToArray(),
            contextMeter = new
            {
                visible = meter.IsVisible,
                percent = meter.PercentUsed,
                label = meter.PercentLabel,
                tooltip = meter.UsedCapacityLabel,
                title = Strings.Get("Chat_ContextMeterTitle"),
                breakdownNote = Strings.Get("Chat_ContextMeterBreakdownNote"),
                compactLabel = Strings.Get("Shell_CompactContextTitle"),
                clearLabel = Strings.Get("Shell_ClearContextTitle"),
                compactingLabel = Strings.Get("Shell_CompactingContext"),
                usedTokens = 0,
                maxTokens = 0,
                canCompact = meter.CompactCommand?.CanExecute(null) == true,
                canClear = meter.ClearCommand?.CanExecute(null) == true,
                isCompacting = meter.IsCompacting,
                isWarning = meter.Pressure is ContextPressureLevel.Elevated or ContextPressureLevel.High,
                isCritical = meter.IsCompactCtaEmphasized,
                categories = meter.Categories.Select(c => new
                {
                    id = c.Id,
                    label = c.Label,
                    tokensLabel = c.TokensLabel,
                    tokens = c.Tokens,
                    share = Math.Max(0.01, c.BarWidth),
                    color = ResolveMeterColor(c.Id)
                }).ToArray()
            },
            debugBar = new
            {
                visible = debugBar.IsVisible,
                statusText = string.IsNullOrWhiteSpace(debugBar.Summary)
                    ? debugBar.PhaseLabel
                    : $"{debugBar.PhaseLabel} · {debugBar.Summary}",
                canReproduced = debugBar.ShowReproduced,
                canStartFix = debugBar.ShowStartFix,
                canReanalyze = debugBar.ShowReanalyze,
                canMarkFixed = debugBar.ShowFixed,
                canNotFixed = debugBar.ShowNotFixed
            },
            planBar = new
            {
                // Visible only while revising — hosts Cancel Revise; Build stays on the timeline card.
                visible = planBar.IsVisible || planBar.IsRevising,
                title = planBar.PhaseLabel,
                statusText = string.IsNullOrWhiteSpace(planBar.TodosSummary)
                    ? planBar.Summary
                    : $"{planBar.Summary} ({planBar.TodosSummary})",
                canBuild = false,
                canRevise = false,
                isRevising = planBar.IsRevising
            },
            questionBar = new
            {
                visible = questionBar.IsVisible,
                showFreeText = questionBar.ShowFreeText,
                questions = questionBar.Items.Select(q => new
                {
                    id = q.Id,
                    prompt = q.Prompt,
                    allowMultiple = q.AllowMultiple,
                    options = q.Options.Select(o => new
                    {
                        id = o.Id,
                        label = o.Label,
                        selected = o.IsSelected
                    }).ToArray()
                }).ToArray()
            },
            errorBanner = new
            {
                visible = _shell.ErrorBanner.IsErrorBannerVisible,
                message = _shell.ErrorBanner.ErrorBannerMessage ?? string.Empty,
                canResume = _shell.ErrorBanner.CanResume,
                isResuming = _shell.ErrorBanner.IsResuming,
                dismissLabel = Strings.Get("Shell_ErrorDismiss"),
                resumeLabel = Strings.Get("Shell_ErrorResume"),
                resumingLabel = Strings.Get("Shell_ErrorResuming")
            }
        };
    }

    private static string ToImageDataUrl(ImageAttachment attachment) =>
        ImageAttachmentDataUrlResolver.ResolveDataUrl(attachment) ?? attachment.DataUrl ?? string.Empty;

    private void OpenNativeContextMenu(ContextMenu menu, JsonElement? parameters)
    {
        CloseNativeMenus();
        var x = GetDouble(parameters, "x") ?? 0;
        var y = GetDouble(parameters, "y") ?? 0;
        var target = _view.PlacementTarget;
        var screenPixels = _view.PointToScreen(new Point(x, y));
        var fromDevice = PresentationSource.FromVisual(target)?.CompositionTarget?.TransformFromDevice
            ?? Matrix.Identity;
        var dip = fromDevice.Transform(screenPixels);
        menu.Placement = PlacementMode.AbsolutePoint;
        menu.PlacementTarget = target;
        menu.HorizontalOffset = dip.X;
        menu.VerticalOffset = dip.Y;
        menu.StaysOpen = false;
        _openNativeMenu = menu;
        menu.Closed += OnNativeMenuClosed;
        menu.IsOpen = true;
    }

    /// <summary>Closes composer Run-on / tool-access menus opened from the React shell.</summary>
    public void CloseNativeMenus()
    {
        var menu = _openNativeMenu;
        if (menu is null)
        {
            return;
        }

        menu.Closed -= OnNativeMenuClosed;
        _openNativeMenu = null;
        if (menu.IsOpen)
        {
            menu.IsOpen = false;
        }
    }

    private void OnNativeMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            menu.Closed -= OnNativeMenuClosed;
        }

        if (ReferenceEquals(sender, _openNativeMenu))
        {
            _openNativeMenu = null;
        }
    }

    private static object[] SerializeContextMenu(ContextMenu menu)
    {
        var list = new List<object>();
        for (var i = 0; i < menu.Items.Count; i++)
        {
            var item = menu.Items[i];
            if (item is Separator)
            {
                list.Add(new { id = $"sep-{i}", label = "", isDivider = true });
                continue;
            }

            if (item is MenuItem mi)
            {
                list.Add(new
                {
                    id = i.ToString(),
                    index = i,
                    label = ExtractMenuHeaderText(mi.Header),
                    selected = mi.IsChecked,
                    disabled = !mi.IsEnabled
                });
            }
        }

        return list.ToArray();
    }

    private static string ExtractMenuHeaderText(object? header)
    {
        switch (header)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case TextBlock block:
                return block.Text ?? string.Empty;
            case DependencyObject root:
            {
                var parts = new List<string>();
                CollectTextBlocks(root, parts);
                return string.Join(" ", parts.Where(static p => !string.IsNullOrWhiteSpace(p)));
            }
            default:
                var fallback = header.ToString() ?? string.Empty;
                return fallback.StartsWith("System.Windows.", StringComparison.Ordinal)
                    ? string.Empty
                    : fallback;
        }
    }

    private static void CollectTextBlocks(DependencyObject root, List<string> parts)
    {
        if (root is TextBlock block && !string.IsNullOrWhiteSpace(block.Text))
        {
            parts.Add(block.Text.Trim());
            return;
        }

        // Headers built in code are not in a visual tree yet; walk logical children.
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dependencyChild)
            {
                CollectTextBlocks(dependencyChild, parts);
            }
        }
    }

    private static void InvokeMenuItem(ContextMenu? menu, int index)
    {
        if (menu is null || index < 0 || index >= menu.Items.Count)
        {
            return;
        }

        if (menu.Items[index] is not MenuItem mi || !mi.IsEnabled)
        {
            return;
        }

        if (mi.Command is not null && mi.Command.CanExecute(mi.CommandParameter))
        {
            mi.Command.Execute(mi.CommandParameter);
            return;
        }

        mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static string ResolveMeterColor(string id) => id switch
    {
        "tools" => "#2563EB",
        "rules" => "#059669",
        "skills" => "#D97706",
        "mcp" => "#0F766E",
        "subagent" => "#3B82F6",
        "conversation" => "#DC2626",
        _ => "#8A8A8A"
    };

    private static string? GetString(JsonElement? element, string name) =>
        JsonElementParams.GetString(element, name);

    private static int? GetInt(JsonElement? element, string name) =>
        JsonElementParams.GetInt32(element, name);

    private static double? GetDouble(JsonElement? element, string name) =>
        JsonElementParams.GetDouble(element, name);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        _view.ShellReady -= OnShellReady;
        _timeline.PlanClarifySubmitRequested -= OnPlanClarifySubmitRequested;
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.ChatPage.PropertyChanged -= OnChatPagePropertyChanged;
        _shell.ChatPage.FocusComposerRequested -= OnFocusComposerRequested;
        _shell.StatusFeedback.PropertyChanged -= OnSubPropertyChanged;
        _shell.ErrorBanner.PropertyChanged -= OnSubPropertyChanged;
        _shell.ComposerHarness.PropertyChanged -= OnSubPropertyChanged;
        _shell.ComposerKnowledge.PropertyChanged -= OnSubPropertyChanged;
        _shell.ContextOccupancy.PropertyChanged -= OnSubPropertyChanged;
        _shell.DebugBar.PropertyChanged -= OnSubPropertyChanged;
        _shell.PlanBar.PropertyChanged -= OnSubPropertyChanged;
        _shell.QuestionBar.PropertyChanged -= OnSubPropertyChanged;

        _shell.ChatPage.PendingImageAttachments.CollectionChanged -= OnCollectionChanged;
        _shell.ChatPage.PendingDocumentAttachments.CollectionChanged -= OnCollectionChanged;
        _shell.ComposerHarness.Tasks.CollectionChanged -= OnCollectionChanged;
        _shell.ComposerHarness.AvailableTeams.CollectionChanged -= OnCollectionChanged;
        _shell.ComposerKnowledge.Modules.CollectionChanged -= OnCollectionChanged;
        _shell.QuestionBar.Items.CollectionChanged -= OnCollectionChanged;
        _shell.QueuedTurns.CollectionChanged -= OnCollectionChanged;
    }
}
