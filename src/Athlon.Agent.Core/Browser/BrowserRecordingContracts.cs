namespace Athlon.Agent.Core.Browser;

public sealed record BrowserRecordingSummary(
    string RecordingId,
    string StartedUtc,
    string? StoppedUtc,
    bool Active,
    int StepCount,
    int NetworkCount,
    string? StartUrl);

public sealed record BrowserRecordingStep(
    long Seq,
    long TimestampMs,
    string Kind,
    string? Action,
    string? Url,
    string? Title,
    string? Role,
    string? Name,
    string? Text,
    string? Selector,
    string? Value,
    string? RequestId,
    string? Method,
    int? Status,
    string? ResourceType,
    string? FrameUrl = null);

public sealed record BrowserRecordingReadResult(
    BrowserRecordingSummary Recording,
    IReadOnlyList<BrowserRecordingStep> Steps,
    int TotalSteps);

public sealed record BrowserRecordingNetworkDetail(
    string RecordingId,
    BrowserNetworkEntryDetail Detail,
    string? RequestBodyPath,
    string? ResponseBodyPath);
