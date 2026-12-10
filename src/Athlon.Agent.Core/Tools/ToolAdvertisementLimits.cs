namespace Athlon.Agent.Core.Tools;

/// <summary>
/// Soft vendor guidance (OpenAI / Gemini) converges on ≤20 tools advertised per model turn.
/// Athlon treats this as a hard cap on the function-calling schema sent to the model.
/// </summary>
public static class ToolAdvertisementLimits
{
    public const int MaxAdvertisedTools = 20;
}
