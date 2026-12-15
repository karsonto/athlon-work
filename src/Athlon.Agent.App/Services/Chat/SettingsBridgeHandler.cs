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
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;
    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public SettingsBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        // React supplies secrets via settings.setSecret — no PasswordBox sync needed.
        _shell.Settings.SyncPendingSecrets = null;

        RegisterMethods(_bridge);
        _shell.Settings.PropertyChanged += OnSettingsPropertyChanged;
        _shell.Settings.SettingsSaved += OnSettingsSaved;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private SettingsViewModel Vm => _shell.Settings;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("settings.getState", _ => BuildStateSnapshot());

        bridge.RegisterSync("settings.navigateChat", _ =>
        {
            _shell.CurrentPage = AppPage.Chat;
            return new { ok = true };
        });

        bridge.Register("settings.checkUpdate", async _ =>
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

        bridge.RegisterSync("settings.setLanguage", parameters =>
        {
            var language = GetString(parameters, "language");
            if (!string.IsNullOrWhiteSpace(language))
            {
                Vm.Language = language;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("settings.patch", parameters =>
        {
            ApplyPatch(parameters);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("settings.setField", parameters =>
        {
            if (!TrySetField(parameters, out var error))
            {
                return new { ok = false, error };
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("settings.save", async _ =>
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

        bridge.RegisterSync("settings.secretStatus", _ => BuildSecretStatus());

        bridge.Register("settings.revealSecret", async parameters =>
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

        bridge.RegisterSync("settings.setSecret", parameters =>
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

        bridge.Register("settings.clearProfileUser", async _ =>
        {
            if (Vm.ClearProfileUserCommand.CanExecute(null))
            {
                await Vm.ClearProfileUserCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true, status = Vm.ProfileStatus };
        });

        bridge.Register("settings.clearProfileLessons", async _ =>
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
    }

    public object BuildStateSnapshot()
    {
        var s = Vm.Settings;
        return new
        {
            settingsStatus = Vm.SettingsStatus,
            language = Vm.Language,
            terminalShell = Vm.TerminalShell,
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

    private static string? MapFieldPath(string path)
    {
        var key = path.Trim().ToLowerInvariant();
        return key switch
        {
            "language" => "language",
            "terminalshell" => "terminalShell",
            "model.provider" or "modelprovider" => "modelProvider",
            "model.endpoint" or "modelendpoint" => "modelEndpoint",
            "model.modelname" or "modelname" => "modelName",
            "model.maxtokens" or "modelmaxtokens" => "modelMaxTokens",
            "model.enablestreaming" or "enablestreaming" => "enableStreaming",
            "model.reasoningeffort" or "modelreasoningeffort" or "reasoningeffort" => "modelReasoningEffort",
            "knowledge.embedding.endpoint" or "embeddingendpoint" => "embeddingEndpoint",
            "knowledge.embedding.model" or "embeddingmodel" => "embeddingModel",
            "knowledge.embedding.dimension" or "embeddingdimension" => "embeddingDimension",
            "knowledge.embedding.batchsize" or "embeddingbatchsize" => "embeddingBatchSize",
            "knowledge.chunking.targetchars" or "chunktargetchars" => "chunkTargetChars",
            "knowledge.chunking.overlapchars" or "chunkoverlapchars" => "chunkOverlapChars",
            "knowledge.search.topk" or "searchtopk" => "searchTopK",
            "knowledge.search.minscore" or "searchminscore" => "searchMinScore",
            "tts.enabled" or "ttsenabled" => "ttsEnabled",
            "tts.endpoint" or "ttsendpoint" => "ttsEndpoint",
            "tts.modelname" or "ttsmodelname" => "ttsModelName",
            "tts.speed" or "ttsspeed" => "ttsSpeed",
            "tts.instructions" or "ttsinstructions" => "ttsInstructions",
            "memory.maxtokens" or "memorymaxtokens" => "memoryMaxTokens",
            "memory.dailyretentiondays" or "memorydailyretentiondays" => "memoryDailyRetentionDays",
            "memory.consolidationgapminutes" or "memoryconsolidationgapminutes" => "memoryConsolidationGapMinutes",
            "profile.enabled" or "profileenabled" => "profileEnabled",
            "profile.backend" or "profilebackend" => "profileBackend",
            "profile.usermaxchars" or "profileusermaxchars" => "profileUserMaxChars",
            "profile.lessonsmaxchars" or "profilelessonsmaxchars" => "profileLessonsMaxChars",
            "contextcompaction.enabled" or "compactionenabled" => "compactionEnabled",
            "contextcompaction.dynamicenabled" or "dynamiccompactionenabled" => "dynamicCompactionEnabled",
            "contextcompaction.requesthygieneenabled" or "requesthistoryhygieneenabled" => "requestHistoryHygieneEnabled",
            "contextcompaction.toolstormenabled" or "toolstormenabled" => "toolStormEnabled",
            "contextcompaction.contextwindowtokens" or "contextwindowtokens" => "contextWindowTokens",
            "contextcompaction.toolstormthreshold" or "toolstormthreshold" => "toolStormThreshold",
            "contextcompaction.maxtoolscreenshots" or "maxtoolscreenshots" => "maxToolScreenshots",
            "mcpsearch.enabled" or "mcpsearchenabled" => "mcpSearchEnabled",
            "mcpsearch.mode" or "mcpsearchmode" => "mcpSearchMode",
            "mcpsearch.autothresholdtoolcount" or "mcpautothresholdtoolcount" => "mcpAutoThresholdToolCount",
            "mcpsearch.autothresholdschemachars" or "mcpautothresholdschemachars" => "mcpAutoThresholdSchemaChars",
            "trainingdata.enabled" or "trainingenabled" => "trainingEnabled",
            "trainingdata.capturesuccessfulturns" or "capturesuccessfulturns" => "captureSuccessfulTurns",
            "trainingdata.capturefailedturns" or "capturefailedturns" => "captureFailedTurns",
            "trainingdata.capturesessionsft" or "capturesessionsft" => "captureSessionSft",
            "trainingdata.captureattempts" or "captureattempts" => "captureAttempts",
            "trainingdata.redactsecrets" or "redactsecrets" => "redactSecrets",
            "computeruse.screenshotlongestedge" or "cuscreenshotlongestedge" => "cuScreenshotLongestEdge",
            "computeruse.screenshotjpegquality" or "cuscreenshotjpegquality" => "cuScreenshotJpegQuality",
            "computeruse.defaultmaxtreedepth" or "cudefaultmaxtreedepth" => "cuDefaultMaxTreeDepth",
            "computeruse.defaultmaxnodes" or "cudefaultmaxnodes" => "cuDefaultMaxNodes",
            "computeruse.settlesampleintervalms" or "cusettlesampleintervalms" => "cuSettleSampleIntervalMs",
            "computeruse.settleminimumsamples" or "cusettleminimumsamples" => "cuSettleMinimumSamples",
            "computeruse.uiacalltimeoutms" or "cuuiacalltimeoutms" => "cuUiaCallTimeoutMs",
            "computeruse.overlayhidedelayms" or "cuoverlayhidedelayms" => "cuOverlayHideDelayMs",
            "computeruse.historyuitreeretention" or "cuhistoryuitreeretention" => "cuHistoryUiTreeRetention",
            "computeruse.screenshotretentionminutes" or "cuscreenshotretentionminutes" => "cuScreenshotRetentionMinutes",
            "computeruse.prunehistoricaluitree" or "cuprunehistoricaluitree" => "cuPruneHistoricalUiTree",
            "computeruse.skipscreenshotforkeyboardactions" or "cuskipscreenshotforkeyboard" => "cuSkipScreenshotForKeyboard",
            _ => null
        };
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

    public void SchedulePushState()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("settings", version, BuildStateSnapshot()));
        }));
    }

    private static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p && TryGetString(p, name, out var value))
        {
            return value;
        }

        return null;
    }

    private static bool TryGetString(JsonElement p, string name, out string value)
    {
        if (p.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                value = el.GetString() ?? string.Empty;
                return true;
            }

            if (el.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                value = el.GetRawText();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool TryGetBool(JsonElement p, string name, out bool value)
    {
        if (p.TryGetProperty(name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Vm.PropertyChanged -= OnSettingsPropertyChanged;
        Vm.SettingsSaved -= OnSettingsSaved;
    }
}
