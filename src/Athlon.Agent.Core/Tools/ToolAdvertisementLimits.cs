namespace Athlon.Agent.Core.Tools;

/// <summary>
/// Soft vendor guidance (OpenAI / Gemini) converges on ≤20 tools advertised per model turn.
/// Used as a baseline hard cap for the local-only surface; Browser/Terminal unlocks are not
/// trimmed. Large MCP catalogs should use <c>mcp_search</c> / <c>mcp_call</c> rather than
/// advertising every tool at once.
/// </summary>
public static class ToolAdvertisementLimits
{
    public const int MaxAdvertisedTools = 20;
}
