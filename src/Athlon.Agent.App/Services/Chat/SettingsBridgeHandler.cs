using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Bridges the React Settings page to <see cref="SettingsViewModel"/>.</summary>
public sealed class SettingsBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly ISettingsBridgeHost _shell;
    private readonly Dispatcher _dispatcher;
    private readonly BridgeStatePusher _pusher;
    private readonly Athlon.Agent.Core.ComputerUse.ICuaApplicationGrantStore _grants;
    private readonly KeepAwakeService? _keepAwake;
    private bool _disposed;

    public SettingsBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        ISettingsBridgeHost shell,
        Dispatcher dispatcher,
        Athlon.Agent.Core.ComputerUse.ICuaApplicationGrantStore? grantStore = null,
        KeepAwakeService? keepAwake = null)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;
        _grants = grantStore ?? new Athlon.Agent.Infrastructure.ComputerUse.JsonCuaApplicationGrantStore();
        _keepAwake = keepAwake;

        // React supplies secrets via settings.setSecret — no PasswordBox sync needed.
        _shell.Settings.SyncPendingSecrets = null;

        _pusher = new BridgeStatePusher(
            "settings",
            _postJson,
            _isReady,
            BuildStateSnapshot,
            _dispatcher);

        RegisterMethods(_bridge);
        _shell.Settings.PropertyChanged += OnSettingsPropertyChanged;
        _shell.Settings.SettingsSaved += OnSettingsSaved;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private SettingsViewModel Vm => _shell.Settings;

    private async Task<object?> ListComputerUseGrantsAsync()
    {
        var grants = await _grants.ListAsync().ConfigureAwait(false);
        return grants.Select(grant => new
        {
            appKey = grant.AppKey,
            displayName = grant.DisplayName,
            decision = grant.Decision.ToString().ToLowerInvariant(),
            decidedAt = grant.DecidedAt
        }).ToArray();
    }

    private async Task<object?> RevokeComputerUseGrantAsync(JsonElement? parameters)
    {
        var appKey = parameters is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("appKey", out var element)
            && element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(appKey))
        {
            return new { revoked = false };
        }

        await _grants.RevokeAsync(appKey).ConfigureAwait(false);
        return new { revoked = true };
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync(WebBridgeMethods.Settings.GetState, _ => BuildStateSnapshot());

        // Computer-use application grants: the user can see and revoke a saved allow/deny here, which
        // is what sends the next use of that application back through the approval card.
        bridge.Register(WebBridgeMethods.Settings.ComputerUseGrants, async (_, _) => await ListComputerUseGrantsAsync());
        bridge.Register(
            WebBridgeMethods.Settings.RevokeComputerUseGrant,
            (parameters, _) => RevokeComputerUseGrantAsync(parameters));

        // Alias of shell.navigateChat — kept for older page builds.
        bridge.RegisterSync(WebBridgeMethods.Settings.NavigateChat, _ =>
        {
            _shell.CurrentPage = AppPage.Chat;
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Settings.CheckUpdate, async _ =>
        {
            var banner = _shell.UpdateBanner;
            if (banner.InstallUpdateFromMenuCommand.CanExecute(null))
            {
                await banner.InstallUpdateFromMenuCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            return new
            {
                ok = true,
                message = banner.HasPendingUpdate
                    ? banner.UpdateBannerText
                    : Strings.Get("Update_UpToDate")
            };
        });

        bridge.RegisterSync(WebBridgeMethods.Settings.SetLanguage, parameters =>
        {
            var language = GetString(parameters, "language");
            if (!string.IsNullOrWhiteSpace(language))
            {
                Vm.Language = language;
                QueuePersistSettings();
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Settings.Patch, parameters =>
        {
            ApplyPatch(parameters);
            QueuePersistSettings();
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync(WebBridgeMethods.Settings.SetField, parameters =>
        {
            if (!TrySetField(parameters, out var error))
            {
                return new { ok = false, error };
            }

            QueuePersistSettings();
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Settings.Save, async _ =>
        {
            // React already pushed secrets via settings.setSecret. Do not let a hidden
            // PasswordBox sync overwrite them with empty values (empty = keep stored).
            Vm.SyncPendingSecrets = null;

            if (Vm.SaveSettingsCommand.CanExecute(null))
            {
                await Vm.SaveSettingsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true, status = Vm.SettingsStatus };
        });

        bridge.RegisterSync(WebBridgeMethods.Settings.SecretStatus, _ => BuildSecretStatus());

        bridge.Register(WebBridgeMethods.Settings.RevealSecret, async parameters =>
        {
            var which = GetString(parameters, "which");
            switch (which)
            {
                case "model" when Vm.ToggleApiKeyRevealCommand.CanExecute(null):
                    await Vm.ToggleApiKeyRevealCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;
                case "embedding" when Vm.ToggleKnowledgeEmbeddingApiKeyRevealCommand.CanExecute(null):
                    await Vm.ToggleKnowledgeEmbeddingApiKeyRevealCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;
                case "tts" when Vm.ToggleTtsApiKeyRevealCommand.CanExecute(null):
                    await Vm.ToggleTtsApiKeyRevealCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;
            }

            SchedulePushState();
            return BuildSecretRevealResult(which);
        });

        bridge.RegisterSync(WebBridgeMethods.Settings.SetSecret, parameters =>
        {
            var which = GetString(parameters, "which");
            var value = GetString(parameters, "value") ?? string.Empty;
            switch (which)
            {
                case "model":
                    Vm.ApiKey = value;
                    break;
                case "embedding":
                    Vm.KnowledgeEmbeddingApiKey = value;
                    break;
                case "tts":
                    Vm.TtsApiKey = value;
                    break;
                default:
                    return new { ok = false, error = "unknown secret" };
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register(WebBridgeMethods.Settings.ClearProfileUser, async _ =>
        {
            if (Vm.ClearProfileUserCommand.CanExecute(null))
            {
                await Vm.ClearProfileUserCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true, status = Vm.ProfileStatus };
        });

        bridge.Register(WebBridgeMethods.Settings.ClearProfileLessons, async _ =>
        {
            if (Vm.ClearProfileLessonsCommand.CanExecute(null))
            {
                await Vm.ClearProfileLessonsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true, status = Vm.ProfileStatus };
        });
    }

    private void ApplyPatch(JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p)
        {
            return;
        }

        var s = Vm.Settings;

        if (TryGetString(p, "language", out var language))
        {
            Vm.Language = language;
        }

        if (TryGetString(p, "terminalShell", out var shell))
        {
            Vm.TerminalShell = shell;
        }

        if (JsonElementParams.GetDouble(p, "fontSize") is { } fontSize)
        {
            s.Ui.FontSize = UiSettings.ClampFontSize(fontSize);
        }
        else if (TryGetString(p, "fontSize", out var fontSizeText)
                 && double.TryParse(fontSizeText, out var parsedFontSize))
        {
            s.Ui.FontSize = UiSettings.ClampFontSize(parsedFontSize);
        }

        if (TryGetBool(p, "autoExpandRunningTools", out var autoExpandRunningTools))
        {
            s.Ui.AutoExpandRunningTools = autoExpandRunningTools;
        }

        if (TryGetString(p, "modelProvider", out var provider))
        {
            s.Model.Provider = provider;
        }

        if (TryGetString(p, "modelEndpoint", out var endpoint))
        {
            s.Model.Endpoint = endpoint;
        }

        if (TryGetString(p, "modelName", out var modelName))
        {
            s.Model.ModelName = modelName;
        }

        if (TryGetString(p, "modelMaxTokens", out var maxTokens))
        {
            Vm.ModelMaxTokensText = maxTokens;
        }

        if (TryGetBool(p, "enableStreaming", out var streaming))
        {
            s.Model.EnableStreaming = streaming;
        }

        if (TryGetString(p, "modelReasoningEffort", out var reasoningEffort))
        {
            s.Model.ReasoningEffort = Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper.Normalize(reasoningEffort);
        }

        if (TryGetString(p, "embeddingEndpoint", out var embEndpoint))
        {
            s.Knowledge.Embedding.Endpoint = embEndpoint;
        }

        if (TryGetString(p, "embeddingModel", out var embModel))
        {
            s.Knowledge.Embedding.Model = embModel;
        }

        if (TryGetString(p, "embeddingDimension", out var embDim))
        {
            Vm.KnowledgeEmbeddingDimensionText = embDim;
        }

        if (TryGetString(p, "embeddingBatchSize", out var embBatch))
        {
            Vm.KnowledgeEmbeddingBatchSizeText = embBatch;
        }

        if (TryGetString(p, "chunkTargetChars", out var chunkTarget))
        {
            Vm.KnowledgeChunkTargetCharsText = chunkTarget;
        }

        if (TryGetString(p, "chunkOverlapChars", out var chunkOverlap))
        {
            Vm.KnowledgeChunkOverlapCharsText = chunkOverlap;
        }

        if (TryGetString(p, "searchTopK", out var topK))
        {
            Vm.KnowledgeSearchTopKText = topK;
        }

        if (TryGetString(p, "searchMinScore", out var minScore))
        {
            Vm.KnowledgeSearchMinScoreText = minScore;
        }

        if (TryGetBool(p, "ttsEnabled", out var ttsEnabled))
        {
            s.Tts.Enabled = ttsEnabled;
        }

        if (TryGetString(p, "ttsEndpoint", out var ttsEndpoint))
        {
            s.Tts.Endpoint = ttsEndpoint;
        }

        if (TryGetString(p, "ttsModelName", out var ttsModel))
        {
            s.Tts.ModelName = ttsModel;
        }

        if (TryGetString(p, "ttsSpeed", out var ttsSpeed))
        {
            Vm.TtsSpeedText = ttsSpeed;
        }

        if (TryGetString(p, "ttsInstructions", out var ttsInstructions))
        {
            s.Tts.Instructions = ttsInstructions;
        }

        if (TryGetString(p, "memoryMaxTokens", out var memMax))
        {
            Vm.MemoryMaxTokensText = memMax;
        }

        if (TryGetString(p, "memoryDailyRetentionDays", out var memDays))
        {
            Vm.MemoryDailyRetentionDaysText = memDays;
        }

        if (TryGetString(p, "memoryConsolidationGapMinutes", out var memGap))
        {
            Vm.MemoryConsolidationGapMinutesText = memGap;
        }

        if (TryGetBool(p, "profileEnabled", out var profileEnabled))
        {
            Vm.ProfileEnabled = profileEnabled;
        }

        if (TryGetString(p, "profileBackend", out var backend)
            && Enum.TryParse<Athlon.Agent.Core.Memory.ProfileBackendKind>(backend, true, out var kind))
        {
            s.Profile.Backend = kind;
        }

        if (TryGetString(p, "profileUserMaxChars", out var profileUser))
        {
            Vm.ProfileUserMaxCharsText = profileUser;
        }

        if (TryGetString(p, "profileLessonsMaxChars", out var profileLessons))
        {
            Vm.ProfileLessonsMaxCharsText = profileLessons;
        }

        if (TryGetBool(p, "compactionEnabled", out var compactionEnabled))
        {
            s.ContextCompaction.Enabled = compactionEnabled;
        }

        if (TryGetBool(p, "dynamicCompactionEnabled", out var dynCompaction))
        {
            s.ContextCompaction.DynamicCompaction.Enabled = dynCompaction;
        }

        if (TryGetString(p, "compactTargetUtilizationPercent", out var targetUtil))
        {
            Vm.CompactTargetUtilizationPercentText = targetUtil;
        }

        if (TryGetString(p, "compactHeadroomTokens", out var headroomTokens))
        {
            Vm.CompactHeadroomTokensText = headroomTokens;
        }

        if (TryGetString(p, "compactionRetryLimit", out var retryLimit))
        {
            Vm.CompactionRetryLimitText = retryLimit;
        }

        if (TryGetBool(p, "requestHistoryHygieneEnabled", out var hygiene))
        {
            s.ContextCompaction.RequestHistoryHygiene.Enabled = hygiene;
        }

        if (TryGetBool(p, "toolStormEnabled", out var toolStorm))
        {
            s.ContextCompaction.ToolStorm.Enabled = toolStorm;
        }

        if (TryGetString(p, "contextWindowTokens", out var ctxTokens))
        {
            Vm.ContextWindowTokensText = ctxTokens;
        }

        if (TryGetString(p, "toolStormThreshold", out var stormThreshold)
            && int.TryParse(stormThreshold, out var stormTh)
            && stormTh > 0)
        {
            s.ContextCompaction.ToolStorm.Threshold = stormTh;
        }

        if (TryGetString(p, "maxToolScreenshots", out var maxShots))
        {
            Vm.MaxToolScreenshotsInModelContextText = maxShots;
        }

        if (TryGetBool(p, "mcpSearchEnabled", out var mcpSearch))
        {
            s.McpSearch.Enabled = mcpSearch;
        }

        if (TryGetString(p, "mcpSearchMode", out var mcpMode))
        {
            s.McpSearch.Mode = mcpMode;
        }

        if (TryGetString(p, "mcpAutoThresholdToolCount", out var mcpTools)
            && int.TryParse(mcpTools, out var mcpToolCount))
        {
            s.McpSearch.AutoThresholdToolCount = mcpToolCount;
        }

        if (TryGetString(p, "mcpAutoThresholdSchemaChars", out var mcpChars)
            && int.TryParse(mcpChars, out var mcpSchemaChars))
        {
            s.McpSearch.AutoThresholdSchemaChars = mcpSchemaChars;
        }

        if (TryGetBool(p, "trainingEnabled", out var training))
        {
            s.TrainingData.Enabled = training;
        }

        if (TryGetBool(p, "captureSuccessfulTurns", out var capOk))
        {
            s.TrainingData.CaptureSuccessfulTurns = capOk;
        }

        if (TryGetBool(p, "captureFailedTurns", out var capFail))
        {
            s.TrainingData.CaptureFailedTurns = capFail;
        }

        if (TryGetBool(p, "captureSessionSft", out var capSft))
        {
            s.TrainingData.CaptureSessionSft = capSft;
        }

        if (TryGetBool(p, "captureAttempts", out var capAttempts))
        {
            s.TrainingData.CaptureAttempts = capAttempts;
        }

        if (TryGetBool(p, "redactSecrets", out var redact))
        {
            s.TrainingData.RedactSecrets = redact;
        }

        if (TryGetString(p, "cuScreenshotLongestEdge", out var cuEdge))
        {
            Vm.ComputerUseScreenshotLongestEdgeText = cuEdge;
        }

        if (TryGetString(p, "cuScreenshotJpegQuality", out var cuJpeg))
        {
            Vm.ComputerUseScreenshotJpegQualityText = cuJpeg;
        }

        if (TryGetString(p, "cuDefaultMaxTreeDepth", out var cuDepth))
        {
            Vm.ComputerUseDefaultMaxTreeDepthText = cuDepth;
        }

        if (TryGetString(p, "cuDefaultMaxNodes", out var cuNodes))
        {
            Vm.ComputerUseDefaultMaxNodesText = cuNodes;
        }

        if (TryGetString(p, "cuSettleSampleIntervalMs", out var cuInterval))
        {
            Vm.ComputerUseSettleSampleIntervalMsText = cuInterval;
        }

        if (TryGetString(p, "cuSettleMinimumSamples", out var cuSamples))
        {
            Vm.ComputerUseSettleMinimumSamplesText = cuSamples;
        }

        if (TryGetString(p, "cuUiaCallTimeoutMs", out var cuUia))
        {
            Vm.ComputerUseUiaCallTimeoutMsText = cuUia;
        }

        if (TryGetString(p, "cuOverlayHideDelayMs", out var cuOverlay))
        {
            Vm.ComputerUseOverlayHideDelayMsText = cuOverlay;
        }

        if (TryGetString(p, "cuHistoryUiTreeRetention", out var cuHist))
        {
            Vm.ComputerUseHistoryUiTreeRetentionText = cuHist;
        }

        if (TryGetBool(p, "cuPruneHistoricalUiTree", out var cuPrune))
        {
            Vm.ComputerUsePruneHistoricalUiTree = cuPrune;
        }

        if (TryGetString(p, "cuScreenshotRetentionMinutes", out var cuRetain))
        {
            Vm.ComputerUseScreenshotRetentionMinutesText = cuRetain;
        }

        if (TryGetBool(p, "cuSkipScreenshotForKeyboard", out var cuSkip))
        {
            s.ComputerUse.SkipScreenshotForKeyboardActions = cuSkip;
        }

        // cuAllowSystemInput is the user-facing inverse of BlockSystemInput.
        if (TryGetBool(p, "cuAllowSystemInput", out var cuAllowSystem))
        {
            s.ComputerUse.BlockSystemInput = !cuAllowSystem;
        }

        if (TryGetBool(p, "cuAutoEscalateSystemInput", out var cuAutoEscalate))
        {
            s.ComputerUse.AutoEscalateUnchangedBackground = cuAutoEscalate;
        }

        if (TryGetBool(p, "cuKeepAgentInForeground", out var cuKeepFg))
        {
            s.ComputerUse.KeepAgentInForeground = cuKeepFg;
        }

        // Power: apply immediately so the toggle takes effect without restarting the app.
        var powerTouched = false;
        if (TryGetBool(p, "keepAwakeWhileRunning", out var keepAwakeWhileRunning))
        {
            s.Power.KeepAwakeWhileRunning = keepAwakeWhileRunning;
            powerTouched = true;
        }

        if (TryGetBool(p, "keepDisplayOn", out var keepDisplayOn))
        {
            s.Power.KeepDisplayOn = keepDisplayOn;
            powerTouched = true;
        }

        if (TryGetBool(p, "preventSleepOnLidClose", out var preventSleepOnLidClose))
        {
            s.Power.PreventSleepOnLidClose = preventSleepOnLidClose;
            powerTouched = true;
        }

        if (powerTouched)
        {
            _keepAwake?.Apply(s.Power);
        }
    }

    public object BuildStateSnapshot()
    {
        var s = Vm.Settings;
        return new
        {
            settingsStatus = Vm.SettingsStatus,
            language = Vm.Language,
            terminalShell = Vm.TerminalShell,
            fontSize = UiSettings.ClampFontSize(s.Ui.FontSize),
            fontSizeMin = UiSettings.FontSizeMin,
            fontSizeMax = UiSettings.FontSizeMax,
            autoExpandRunningTools = s.Ui.AutoExpandRunningTools,
            languageOptions = Vm.LanguageOptions.Select(o => new { value = o.Value, label = o.DisplayName }),
            terminalShellOptions = Vm.TerminalShellOptions.Select(o => new { value = o.Value, label = o.DisplayName }),
            profileBackendOptions = Vm.ProfileBackendOptions.Select(o => new
            {
                value = o.Value.ToString(),
                label = o.DisplayName,
                disabled = !o.IsSelectable
            }),
            modelProvider = s.Model.Provider,
            modelEndpoint = s.Model.Endpoint,
            modelName = s.Model.ModelName,
            modelMaxTokens = Vm.ModelMaxTokensText,
            enableStreaming = s.Model.EnableStreaming,
            modelReasoningEffort = Athlon.Agent.Infrastructure.Chat.ReasoningEffortMapper.Normalize(s.Model.ReasoningEffort),
            embeddingEndpoint = s.Knowledge.Embedding.Endpoint,
            embeddingModel = s.Knowledge.Embedding.Model,
            embeddingDimension = Vm.KnowledgeEmbeddingDimensionText,
            embeddingBatchSize = Vm.KnowledgeEmbeddingBatchSizeText,
            chunkTargetChars = Vm.KnowledgeChunkTargetCharsText,
            chunkOverlapChars = Vm.KnowledgeChunkOverlapCharsText,
            searchTopK = Vm.KnowledgeSearchTopKText,
            searchMinScore = Vm.KnowledgeSearchMinScoreText,
            ttsEnabled = s.Tts.Enabled,
            ttsEndpoint = s.Tts.Endpoint,
            ttsModelName = s.Tts.ModelName,
            ttsVoice = s.Tts.Voice,
            ttsSpeed = Vm.TtsSpeedText,
            ttsInstructions = s.Tts.Instructions,
            memoryMaxTokens = Vm.MemoryMaxTokensText,
            memoryDailyRetentionDays = Vm.MemoryDailyRetentionDaysText,
            memoryConsolidationGapMinutes = Vm.MemoryConsolidationGapMinutesText,
            profileEnabled = Vm.ProfileEnabled,
            profileBackend = s.Profile.Backend.ToString(),
            profileUserMaxChars = Vm.ProfileUserMaxCharsText,
            profileLessonsMaxChars = Vm.ProfileLessonsMaxCharsText,
            profileDirectoryPath = Vm.ProfileDirectoryPath,
            profileStatus = Vm.ProfileStatus,
            canClearProfile = Vm.CanClearProfile,
            compactionEnabled = s.ContextCompaction.Enabled,
            dynamicCompactionEnabled = s.ContextCompaction.DynamicCompaction.Enabled,
            compactTargetUtilizationPercent = Vm.CompactTargetUtilizationPercentText,
            compactHeadroomTokens = Vm.CompactHeadroomTokensText,
            compactionRetryLimit = Vm.CompactionRetryLimitText,
            requestHistoryHygieneEnabled = s.ContextCompaction.RequestHistoryHygiene.Enabled,
            toolStormEnabled = s.ContextCompaction.ToolStorm.Enabled,
            contextWindowTokens = Vm.ContextWindowTokensText,
            toolStormThreshold = s.ContextCompaction.ToolStorm.Threshold.ToString(),
            maxToolScreenshots = Vm.MaxToolScreenshotsInModelContextText,
            mcpSearchEnabled = s.McpSearch.Enabled,
            mcpSearchMode = s.McpSearch.Mode,
            mcpAutoThresholdToolCount = s.McpSearch.AutoThresholdToolCount.ToString(),
            mcpAutoThresholdSchemaChars = s.McpSearch.AutoThresholdSchemaChars.ToString(),
            trainingEnabled = s.TrainingData.Enabled,
            captureSuccessfulTurns = s.TrainingData.CaptureSuccessfulTurns,
            captureFailedTurns = s.TrainingData.CaptureFailedTurns,
            captureSessionSft = s.TrainingData.CaptureSessionSft,
            captureAttempts = s.TrainingData.CaptureAttempts,
            redactSecrets = s.TrainingData.RedactSecrets,
            cuScreenshotLongestEdge = Vm.ComputerUseScreenshotLongestEdgeText,
            cuScreenshotJpegQuality = Vm.ComputerUseScreenshotJpegQualityText,
            cuDefaultMaxTreeDepth = Vm.ComputerUseDefaultMaxTreeDepthText,
            cuDefaultMaxNodes = Vm.ComputerUseDefaultMaxNodesText,
            cuSettleSampleIntervalMs = Vm.ComputerUseSettleSampleIntervalMsText,
            cuSettleMinimumSamples = Vm.ComputerUseSettleMinimumSamplesText,
            cuUiaCallTimeoutMs = Vm.ComputerUseUiaCallTimeoutMsText,
            cuOverlayHideDelayMs = Vm.ComputerUseOverlayHideDelayMsText,
            cuHistoryUiTreeRetention = Vm.ComputerUseHistoryUiTreeRetentionText,
            cuPruneHistoricalUiTree = Vm.ComputerUsePruneHistoricalUiTree,
            cuScreenshotRetentionMinutes = Vm.ComputerUseScreenshotRetentionMinutesText,
            cuSkipScreenshotForKeyboard = s.ComputerUse.SkipScreenshotForKeyboardActions,
            cuAllowSystemInput = !s.ComputerUse.BlockSystemInput,
            cuAutoEscalateSystemInput = s.ComputerUse.AutoEscalateUnchangedBackground,
            cuKeepAgentInForeground = s.ComputerUse.KeepAgentInForeground,
            keepAwakeWhileRunning = s.Power.KeepAwakeWhileRunning,
            keepDisplayOn = s.Power.KeepDisplayOn,
            preventSleepOnLidClose = s.Power.PreventSleepOnLidClose,
            keepAwakeActive = _keepAwake?.IsKeepingAwake ?? false,
            lidOverrideActive = _keepAwake?.IsLidOverrideActive ?? false,
            lidOverrideError = _keepAwake?.LidOverrideError,
            about = new
            {
                productName = AppVersionInfo.ProductName,
                version = AppVersionInfo.VersionDisplay,
                description = Strings.Get("About_Description"),
                contact = Strings.Get("About_Contact"),
                logoUrl = ChatMarkdownAssets.VirtualBaseUrl + "app-icon-128.png" + ChatMarkdownAssets.AssetCacheQuery,
            },
            hasStoredApiKey = Vm.HasStoredApiKey,
            isApiKeyRevealed = Vm.IsApiKeyRevealed,
            showApiKeyMask = Vm.ShowApiKeyMask,
            hasStoredKnowledgeEmbeddingApiKey = Vm.HasStoredKnowledgeEmbeddingApiKey,
            isKnowledgeEmbeddingApiKeyRevealed = Vm.IsKnowledgeEmbeddingApiKeyRevealed,
            showKnowledgeEmbeddingApiKeyMask = Vm.ShowKnowledgeEmbeddingApiKeyMask,
            hasStoredTtsApiKey = Vm.HasStoredTtsApiKey,
            isTtsApiKeyRevealed = Vm.IsTtsApiKeyRevealed,
            showTtsApiKeyMask = Vm.ShowTtsApiKeyMask,
            secrets = BuildSecretStatus(),
        };
    }

    /// <summary>Flags only. Plaintext API keys stay on the host and never enter statePatch.</summary>
    private object BuildSecretStatus() => new
    {
        model = new
        {
            hasStored = Vm.HasStoredApiKey,
            revealed = Vm.IsApiKeyRevealed,
            showMask = Vm.ShowApiKeyMask
        },
        embedding = new
        {
            hasStored = Vm.HasStoredKnowledgeEmbeddingApiKey,
            revealed = Vm.IsKnowledgeEmbeddingApiKeyRevealed,
            showMask = Vm.ShowKnowledgeEmbeddingApiKeyMask
        },
        tts = new
        {
            hasStored = Vm.HasStoredTtsApiKey,
            revealed = Vm.IsTtsApiKeyRevealed,
            showMask = Vm.ShowTtsApiKeyMask
        }
    };

    private object BuildSecretRevealResult(string? which)
    {
        var revealed = which switch
        {
            "model" => Vm.IsApiKeyRevealed,
            "embedding" => Vm.IsKnowledgeEmbeddingApiKeyRevealed,
            "tts" => Vm.IsTtsApiKeyRevealed,
            _ => false
        };
        var hasStored = which switch
        {
            "model" => Vm.HasStoredApiKey,
            "embedding" => Vm.HasStoredKnowledgeEmbeddingApiKey,
            "tts" => Vm.HasStoredTtsApiKey,
            _ => false
        };

        // Plaintext is returned only on this explicit reveal RPC, never via statePatch.
        string? value = revealed
            ? which switch
            {
                "model" => Vm.ApiKey,
                "embedding" => Vm.KnowledgeEmbeddingApiKey,
                "tts" => Vm.TtsApiKey,
                _ => null
            }
            : null;

        return new { ok = true, which, revealed, hasStored, value };
    }

    private bool TrySetField(JsonElement? parameters, out string error)
    {
        error = string.Empty;
        if (parameters is not { ValueKind: JsonValueKind.Object } p
            || !p.TryGetProperty("path", out var pathEl)
            || pathEl.ValueKind != JsonValueKind.String
            || !p.TryGetProperty("value", out var value))
        {
            error = "missing path or value";
            return false;
        }

        var path = pathEl.GetString() ?? string.Empty;
        if (IsSecretPath(path))
        {
            error = "use settings.setSecret";
            return false;
        }

        var flat = MapFieldPath(path);
        if (flat is null)
        {
            error = "unknown field";
            return false;
        }

        var payload = JsonSerializer.SerializeToElement(
            new Dictionary<string, JsonElement> { [flat] = value });
        ApplyPatch(payload);
        return true;
    }

    private static bool IsSecretPath(string path)
    {
        var compact = path.Replace(".", "", StringComparison.Ordinal).ToLowerInvariant();
        return compact is "apikey" or "modelapikey" or "embeddingapikey" or "knowledgeembeddingapikey" or "ttsapikey"
            || compact.EndsWith("apikey", StringComparison.Ordinal);
    }

    private static string? MapFieldPath(string path) => SettingsFieldPaths.Map(path);

    private void QueuePersistSettings() => _ = PersistSettingsAfterMutationAsync();

    private async Task PersistSettingsAfterMutationAsync()
    {
        try
        {
            // React may also call settings.save; double-write is fine and covers
            // paths that only mutate memory (e.g. setLanguage).
            Vm.SyncPendingSecrets = null;
            if (Vm.SaveSettingsCommand.CanExecute(null))
            {
                await Vm.SaveSettingsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
        }
        catch
        {
            // Best-effort autosave; the next mutation retries.
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.ApiKey)
            or nameof(SettingsViewModel.KnowledgeEmbeddingApiKey)
            or nameof(SettingsViewModel.TtsApiKey))
        {
            return;
        }

        SchedulePushState();
    }

    private void OnSettingsSaved(object? sender, EventArgs e) => SchedulePushState();

    public void SchedulePushState() => _pusher.Schedule();

    private static string? GetString(JsonElement? parameters, string name) =>
        JsonElementParams.GetString(parameters, name);

    private static bool TryGetString(JsonElement p, string name, out string value) =>
        JsonElementParams.TryGetString(p, name, out value);

    private static bool TryGetBool(JsonElement p, string name, out bool value) =>
        JsonElementParams.TryGetBool(p, name, out value);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        Vm.PropertyChanged -= OnSettingsPropertyChanged;
        Vm.SettingsSaved -= OnSettingsSaved;
    }
}
