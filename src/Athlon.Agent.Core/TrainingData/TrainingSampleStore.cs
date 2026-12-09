using System.Collections.Concurrent;
using System.Text.Json;
using Athlon.Agent.Core.Events;

namespace Athlon.Agent.Core.TrainingData;

/// <summary>
/// 默认训练数据采集器。旁路写入 HuggingFace/TRL 兼容 JSONL；默认关闭。
/// </summary>
public sealed class TrainingSampleStore : ITrainingDataCollector, IDisposable
{
    private readonly TrainingDataSettings _settings;
    private readonly IAppLogger _logger;
    private readonly string _outputDir;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _sessionSftRecorded = new(StringComparer.Ordinal);
    private StreamWriter? _sftWriter;
    private StreamWriter? _dpoWriter;
    private StreamWriter? _rewardWriter;
    private StreamWriter? _feedbackWriter;
    private string? _sftDate;
    private string? _dpoDate;
    private string? _rewardDate;
    private string? _feedbackDate;
    private bool _disposed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public TrainingSampleStore(TrainingDataSettings settings, IAppLogger logger)
    {
        _settings = settings;
        _logger = logger.ForContext("TrainingSampleStore");
        _outputDir = ResolveOutputDirectory(settings.OutputDirectory);
        Directory.CreateDirectory(_outputDir);
    }

    public async Task RecordTurnAsync(
        AgentSession session,
        TurnOutcomeKind outcome,
        CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled)
            return;

        try
        {
            var wrote = 0;

            if (outcome == TurnOutcomeKind.Completed)
            {
                if (ShouldSample(_settings.SampleRate))
                {
                    foreach (var sample in TurnTrajectoryExtractor.ExtractCorrectionSamples(session))
                    {
                        await WriteSampleAsync(sample, cancellationToken).ConfigureAwait(false);
                        wrote++;
                    }

                    foreach (var sample in TurnTrajectoryExtractor.ExtractOverflowRecoverySamples(session))
                    {
                        await WriteSampleAsync(sample, cancellationToken).ConfigureAwait(false);
                        wrote++;
                    }

                    foreach (var pair in TurnTrajectoryExtractor.ExtractPreferencePairs(session))
                    {
                        await WriteDpoSampleAsync(pair, cancellationToken).ConfigureAwait(false);
                        wrote++;
                    }

                    foreach (var pair in TurnTrajectoryExtractor.ExtractToolSelectionPreferencePairs(session))
                    {
                        await WriteDpoSampleAsync(pair, cancellationToken).ConfigureAwait(false);
                        wrote++;
                    }
                }

                if (_settings.CaptureSuccessfulTurns && ShouldSample(_settings.SuccessTurnSampleRate))
                {
                    var success = TurnTrajectoryExtractor.ExtractSuccessfulTurnSample(session);
                    if (success is not null)
                    {
                        await WriteSampleAsync(success, cancellationToken).ConfigureAwait(false);
                        wrote++;
                    }
                }
            }

            if (_settings.CaptureFailedTurns
                || outcome == TurnOutcomeKind.Completed
                || outcome is TurnOutcomeKind.Cancelled
                    or TurnOutcomeKind.Failed
                    or TurnOutcomeKind.MaxToolRoundsReached)
            {
                if (outcome != TurnOutcomeKind.Completed || _settings.CaptureSuccessfulTurns || wrote > 0
                    || ShouldSample(_settings.SampleRate))
                {
                    var reward = TurnTrajectoryExtractor.ExtractRewardTrajectory(session, outcome);
                    if (reward is not null
                        && (outcome != TurnOutcomeKind.Completed
                            || _settings.CaptureSuccessfulTurns
                            || reward.Rewards.GetValueOrDefault("has_tools") > 0))
                    {
                        // Always capture non-completed outcomes when CaptureFailedTurns; completed when sampled.
                        var captureReward = outcome != TurnOutcomeKind.Completed
                            ? _settings.CaptureFailedTurns
                            : true;
                        if (captureReward)
                        {
                            await WriteRewardSampleAsync(reward, cancellationToken).ConfigureAwait(false);
                            wrote++;
                        }
                    }
                }
            }

            if (wrote > 0)
            {
                _logger.Information(
                    "Saved {Count} training artifacts for session {SessionId} (outcome={Outcome})",
                    wrote,
                    session.Id,
                    outcome);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Training data extraction failed: {Error}", ex.Message);
        }
    }

    public async Task RecordSessionAsync(AgentSession session, int totalTokens, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled || !_settings.CaptureSessionSft)
            return;

        if (session.Messages.Count == 0)
            return;

        // Sample before marking recorded, otherwise a miss permanently skips this session.
        if (!ShouldSample(_settings.SampleRate))
            return;

        if (!_sessionSftRecorded.TryAdd(session.Id, 0))
            return;

        try
        {
            var sample = TurnTrajectoryExtractor.ExtractFullSession(session, totalTokens);
            sample.Metadata.Outcome = "session";
            await WriteSampleAsync(sample, cancellationToken).ConfigureAwait(false);
            _logger.Information(
                "Saved full session sample for session {SessionId} ({Tokens} tokens)",
                session.Id,
                totalTokens);
        }
        catch (Exception ex)
        {
            _sessionSftRecorded.TryRemove(session.Id, out _);
            _logger.Warning("Training data extraction failed: {Error}", ex.Message);
        }
    }

    public async Task RecordFeedbackAsync(TrainingFeedbackSample feedback, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled)
            return;

        try
        {
            await WriteFeedbackSampleAsync(feedback, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning("Training feedback write failed: {Error}", ex.Message);
        }
    }

    private static bool ShouldSample(double rate)
    {
        if (rate >= 1.0)
            return true;
        if (rate <= 0)
            return false;
        return Random.Shared.NextDouble() <= rate;
    }

    private async Task WriteSampleAsync(TrainingSample sample, CancellationToken cancellationToken)
    {
        MaybeRedact(sample.Messages);
        var line = JsonSerializer.Serialize(sample, JsonOptions);
        await AppendLineAsync(() => GetSftWriter(), line, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteDpoSampleAsync(DpoPreferenceSample sample, CancellationToken cancellationToken)
    {
        MaybeRedact(sample.Prompt);
        MaybeRedact(sample.Chosen);
        MaybeRedact(sample.Rejected);
        var line = JsonSerializer.Serialize(sample, JsonOptions);
        await AppendLineAsync(() => GetDpoWriter(), line, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteRewardSampleAsync(RewardTrajectorySample sample, CancellationToken cancellationToken)
    {
        MaybeRedact(sample.Messages);
        var line = JsonSerializer.Serialize(sample, JsonOptions);
        await AppendLineAsync(() => GetRewardWriter(), line, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteFeedbackSampleAsync(TrainingFeedbackSample sample, CancellationToken cancellationToken)
    {
        var line = JsonSerializer.Serialize(sample, JsonOptions);
        await AppendLineAsync(() => GetFeedbackWriter(), line, cancellationToken).ConfigureAwait(false);
    }

    private async Task AppendLineAsync(Func<StreamWriter> writerFactory, string line, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var writer = writerFactory();
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void MaybeRedact(List<TrainingMessage> messages)
    {
        if (!_settings.RedactSecrets)
            return;

        foreach (var msg in messages)
        {
            if (!string.IsNullOrEmpty(msg.Content))
                msg.Content = SecretRedactor.Redact(msg.Content);
            if (!string.IsNullOrEmpty(msg.Reasoning))
                msg.Reasoning = SecretRedactor.Redact(msg.Reasoning);
            if (msg.ToolCalls is null)
                continue;
            foreach (var call in msg.ToolCalls)
            {
                call.Function.Arguments = SecretRedactor.Redact(call.Function.Arguments);
            }
        }
    }

    private StreamWriter GetSftWriter() => GetDatedWriter(ref _sftWriter, ref _sftDate, "sft-traces");
    private StreamWriter GetDpoWriter() => GetDatedWriter(ref _dpoWriter, ref _dpoDate, "dpo-preference");
    private StreamWriter GetRewardWriter() => GetDatedWriter(ref _rewardWriter, ref _rewardDate, "reward-trajectories");
    private StreamWriter GetFeedbackWriter() => GetDatedWriter(ref _feedbackWriter, ref _feedbackDate, "feedback");

    private StreamWriter GetDatedWriter(ref StreamWriter? writer, ref string? dateStamp, string prefix)
    {
        var date = DateTime.UtcNow.ToString("yyyy-MM-dd");
        if (writer is not null && dateStamp == date)
            return writer;

        writer?.Dispose();
        dateStamp = date;
        var filePath = Path.Combine(_outputDir, $"{prefix}-{date}.jsonl");
        // FileShare.ReadWrite：Windows 上允许外部/测试在追加写入时并发读取 JSONL。
        var stream = new FileStream(
            filePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return writer;
    }

    public static string ResolveOutputDirectory(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return configuredPath;

        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(baseDir, ".athlon-agent", "training-data");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Wait();
        try
        {
            _sftWriter?.Dispose();
            _dpoWriter?.Dispose();
            _rewardWriter?.Dispose();
            _feedbackWriter?.Dispose();
            _sftWriter = _dpoWriter = _rewardWriter = _feedbackWriter = null;
        }
        finally
        {
            _lock.Release();
            _lock.Dispose();
        }
    }
}

/// <summary>训练数据采集配置。</summary>
public sealed class TrainingDataSettings
{
    public bool Enabled { get; set; }

    public string? OutputDirectory { get; set; }

    /// <summary>纠错 / DPO / 全会话采样率 0~1。</summary>
    public double SampleRate { get; set; } = 1.0;

    /// <summary>成功含工具 turn 的独立采样率。</summary>
    public double SuccessTurnSampleRate { get; set; } = 0.2;

    public bool CaptureSuccessfulTurns { get; set; } = true;

    public bool CaptureFailedTurns { get; set; } = true;

    public bool CaptureSessionSft { get; set; } = true;

    public bool CaptureAttempts { get; set; } = true;

    public bool RedactSecrets { get; set; } = true;
}

internal static class SecretRedactor
{
    private static readonly System.Text.RegularExpressions.Regex ApiKeyLike =
        new(@"(?i)(api[_-]?key|token|bearer|authorization)\s*[:=]\s*['\""]?[A-Za-z0-9_\-.]{8,}",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex HomePath =
        new(@"(?i)(/Users/[^/\s]+|/home/[^/\s]+|C:\\Users\\[^\\\s]+)",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;
        var text = ApiKeyLike.Replace(input, "$1=***");
        return HomePath.Replace(text, "<home>");
    }
}
