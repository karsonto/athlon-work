using System.Text;
using System.Text.Json;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Infrastructure.Storage;

namespace Athlon.Agent.Infrastructure.Browser;

/// <summary>Session-scoped browser recording files under <c>browser-recordings/</c>.</summary>
public sealed class BrowserRecordingFileStore(SessionDirectoryService sessionDirectories)
{
    public const string FolderName = "browser-recordings";
    public const int MaxBodyBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions JsonlOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string GetRecordingDirectory(string sessionId, string recordingId) =>
        Path.Combine(sessionDirectories.GetSessionDirectory(sessionId), FolderName, Sanitize(recordingId));

    public BrowserRecordingSummary Start(string sessionId, string recordingId, string? startUrl)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "network"));
        Directory.CreateDirectory(Path.Combine(dir, "bodies"));

        var summary = new BrowserRecordingSummary(
            recordingId,
            DateTimeOffset.UtcNow.ToString("O"),
            StoppedUtc: null,
            Active: true,
            StepCount: 0,
            NetworkCount: 0,
            startUrl);
        WriteMeta(dir, summary);
        File.WriteAllText(Path.Combine(dir, "trace.jsonl"), string.Empty, SessionDirectoryService.Utf8Bom);
        return summary;
    }

    public void AppendStep(string sessionId, string recordingId, BrowserRecordingStep step)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        var line = JsonSerializer.Serialize(step, JsonlOptions) + Environment.NewLine;
        File.AppendAllText(Path.Combine(dir, "trace.jsonl"), line, SessionDirectoryService.Utf8Bom);
        var meta = ReadMeta(dir) ?? throw new InvalidOperationException($"Recording '{recordingId}' was not found.");
        WriteMeta(dir, meta with
        {
            StepCount = meta.StepCount + 1,
            NetworkCount = string.Equals(step.Kind, "network", StringComparison.OrdinalIgnoreCase)
                ? meta.NetworkCount + 1
                : meta.NetworkCount
        });
    }

    public void WriteNetworkDetail(string sessionId, string recordingId, BrowserNetworkEntryDetail detail)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        var id = Sanitize(detail.Summary.RequestId);
        string? requestPath = null;
        string? responsePath = null;

        if (!string.IsNullOrEmpty(detail.RequestBody))
        {
            requestPath = Path.Combine("bodies", id + ".req.txt");
            WriteBody(Path.Combine(dir, requestPath), detail.RequestBody);
        }

        if (!string.IsNullOrEmpty(detail.ResponseBody))
        {
            responsePath = Path.Combine("bodies", id + (detail.ResponseBodyIsBase64 ? ".res.b64" : ".res.txt"));
            WriteBody(Path.Combine(dir, responsePath), detail.ResponseBody);
        }

        var stored = detail with
        {
            RequestBody = requestPath,
            ResponseBody = responsePath
        };
        File.WriteAllText(
            Path.Combine(dir, "network", id + ".json"),
            JsonSerializer.Serialize(stored, JsonOptions),
            SessionDirectoryService.Utf8Bom);
    }

    public BrowserRecordingSummary Stop(string sessionId, string recordingId)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        var meta = ReadMeta(dir) ?? throw new InvalidOperationException($"Recording '{recordingId}' was not found.");
        var stopped = meta with
        {
            Active = false,
            StoppedUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        WriteMeta(dir, stopped);
        return stopped;
    }

    public IReadOnlyList<BrowserRecordingSummary> List(string sessionId)
    {
        var root = Path.Combine(sessionDirectories.GetSessionDirectory(sessionId), FolderName);
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory.GetDirectories(root)
            .Select(ReadMeta)
            .Where(summary => summary is not null)
            .Cast<BrowserRecordingSummary>()
            .OrderByDescending(summary => summary.StartedUtc, StringComparer.Ordinal)
            .ToArray();
    }

    public BrowserRecordingReadResult Read(string sessionId, string recordingId, int offset, int limit)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        var meta = ReadMeta(dir) ?? throw new InvalidOperationException($"Recording '{recordingId}' was not found.");
        var path = Path.Combine(dir, "trace.jsonl");
        var steps = new List<BrowserRecordingStep>();
        if (File.Exists(path))
        {
            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var step = JsonSerializer.Deserialize<BrowserRecordingStep>(line, JsonlOptions);
                if (step is not null)
                {
                    steps.Add(BrowserRecordingRedactor.Redact(step));
                }
            }
        }

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit <= 0 ? 100 : limit, 1, 500);
        var page = steps.Skip(offset).Take(limit).ToArray();
        return new BrowserRecordingReadResult(meta, page, steps.Count);
    }

    public BrowserRecordingNetworkDetail GetNetwork(string sessionId, string recordingId, string requestId)
    {
        var dir = GetRecordingDirectory(sessionId, recordingId);
        var id = Sanitize(requestId);
        var path = Path.Combine(dir, "network", id + ".json");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Request '{requestId}' was not found in recording '{recordingId}'.");
        }

        var stored = JsonSerializer.Deserialize<BrowserNetworkEntryDetail>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidOperationException($"Request '{requestId}' could not be read.");

        var requestBody = ReadBody(dir, stored.RequestBody);
        var responseBody = ReadBody(dir, stored.ResponseBody);
        var detail = stored with
        {
            RequestBody = requestBody,
            ResponseBody = responseBody,
            ResponseBodyIsBase64 = stored.ResponseBody?.EndsWith(".b64", StringComparison.OrdinalIgnoreCase) == true
        };

        return new BrowserRecordingNetworkDetail(
            recordingId,
            BrowserRecordingRedactor.Redact(detail),
            stored.RequestBody,
            stored.ResponseBody);
    }

    private static void WriteMeta(string dir, BrowserRecordingSummary summary) =>
        File.WriteAllText(Path.Combine(dir, "meta.json"), JsonSerializer.Serialize(summary, JsonOptions), SessionDirectoryService.Utf8Bom);

    private static BrowserRecordingSummary? ReadMeta(string dir)
    {
        var path = Path.Combine(dir, "meta.json");
        if (!File.Exists(path))
        {
            return null;
        }

        return JsonSerializer.Deserialize<BrowserRecordingSummary>(File.ReadAllText(path), JsonOptions);
    }

    private static void WriteBody(string path, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        if (bytes.Length > MaxBodyBytes)
        {
            File.WriteAllBytes(path, bytes.AsSpan(0, MaxBodyBytes).ToArray());
            return;
        }

        File.WriteAllText(path, body, SessionDirectoryService.Utf8Bom);
    }

    private static string? ReadBody(string dir, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative))
        {
            return null;
        }

        var path = Path.Combine(dir, relative);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    internal static string Sanitize(string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Recording id is required.", nameof(value));
        }

        var chars = trimmed.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        return new string(chars);
    }
}
