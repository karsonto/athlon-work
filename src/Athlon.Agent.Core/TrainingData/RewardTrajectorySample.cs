using System.Text.Json.Serialization;

namespace Athlon.Agent.Core.TrainingData;

/// <summary>
/// Turn-level trajectory with verifiable reward labels for offline GRPO / filtering.
/// </summary>
public sealed class RewardTrajectorySample
{
    [JsonPropertyName("messages")]
    public required List<TrainingMessage> Messages { get; set; }

    [JsonPropertyName("rewards")]
    public required Dictionary<string, double> Rewards { get; set; }

    [JsonPropertyName("metadata")]
    public required RewardMetadata Metadata { get; set; }
}

public sealed class RewardMetadata
{
    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = "1";

    [JsonPropertyName("source")]
    public required string Source { get; set; }

    [JsonPropertyName("sessionId")]
    public string? SessionId { get; set; }

    [JsonPropertyName("turnId")]
    public string? TurnId { get; set; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("toolsUsed")]
    public List<string>? ToolsUsed { get; set; }

    [JsonPropertyName("extractedAt")]
    public DateTime ExtractedAt { get; set; }

    [JsonPropertyName("errorClass")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorClass { get; set; }
}

/// <summary>Explicit human feedback row (thumbs / patch accept).</summary>
public sealed class TrainingFeedbackSample
{
    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = "1";

    [JsonPropertyName("sessionId")]
    public required string SessionId { get; set; }

    [JsonPropertyName("messageId")]
    public required string MessageId { get; set; }

    /// <summary>up | down | applied | reverted</summary>
    [JsonPropertyName("rating")]
    public required string Rating { get; set; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }
}
