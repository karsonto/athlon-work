using System.Text;
using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.TrainingData;

namespace Athlon.Agent.Infrastructure;

/// <summary>
/// Accepts Athlon Web pairwise DPO samples and appends them to training-data JSONL.
/// </summary>
public sealed class AthlonWebTrainingIngest
{
    public const string DpoPath = "/v1/training/dpo";

    private static readonly SemaphoreSlim WriteLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppSettings _settings;

    public AthlonWebTrainingIngest(AppSettings settings)
    {
        _settings = settings;
    }

    public static bool IsDpoIngestRequest(string? httpMethod, Uri? url)
    {
        if (!string.Equals(httpMethod, "POST", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(httpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = url?.AbsolutePath.TrimEnd('/');
        return string.Equals(path, DpoPath, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<(int StatusCode, string ContentType, string Body)> HandleAsync(
        Stream requestBody,
        string? httpMethod,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(httpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            return (204, "text/plain; charset=utf-8", string.Empty);
        }

        if (!_settings.TrainingData.Enabled)
        {
            return (403, "application/json; charset=utf-8",
                """{"ok":false,"error":"Training data collection is disabled in Athlon settings."}""");
        }

        string json;
        using (var reader = new StreamReader(requestBody, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return (400, "application/json; charset=utf-8", """{"ok":false,"error":"Empty body."}""");
        }

        DpoPreferenceSample? sample;
        try
        {
            sample = JsonSerializer.Deserialize<DpoPreferenceSample>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return (400, "application/json; charset=utf-8", """{"ok":false,"error":"Invalid JSON."}""");
        }

        if (sample?.Prompt is null || sample.Chosen is null || sample.Rejected is null || sample.Metadata is null)
        {
            return (400, "application/json; charset=utf-8",
                """{"ok":false,"error":"Expected prompt/chosen/rejected/metadata."}""");
        }

        if (sample.Prompt.Count == 0 || sample.Chosen.Count == 0 || sample.Rejected.Count == 0)
        {
            return (400, "application/json; charset=utf-8",
                """{"ok":false,"error":"prompt/chosen/rejected must be non-empty."}""");
        }

        if (string.IsNullOrWhiteSpace(sample.Metadata.Source))
        {
            sample.Metadata.Source = "athlon-web-pairwise";
        }

        sample.Metadata.ExtractedAt = DateTime.UtcNow;

        var dir = TrainingSampleStore.ResolveOutputDirectory(_settings.TrainingData.OutputDirectory);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"dpo-preference-{DateTime.UtcNow:yyyy-MM-dd}.jsonl");
        var line = JsonSerializer.Serialize(sample, JsonOptions) + Environment.NewLine;

        await WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(path, line, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            WriteLock.Release();
        }

        return (200, "application/json; charset=utf-8", """{"ok":true}""");
    }
}
