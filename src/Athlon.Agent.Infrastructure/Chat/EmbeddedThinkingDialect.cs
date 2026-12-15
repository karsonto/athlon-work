using System.Text.Json;
using Athlon.Agent.Core.Chat;

namespace Athlon.Agent.Infrastructure.Chat;

/// <summary>
/// OpenAI-compatible messages whose answer embeds thinking between provider-specific tags
/// (e.g. redacted_thinking / think). Prefer this over <see cref="OpenAiCompatibleDialect"/>
/// when tags are present so content is peeled even if a dedicated reasoning field also exists.
/// </summary>
internal sealed class EmbeddedThinkingDialect : IChatResponseDialect
{
    // Angle-bracket tags as Unicode escapes so source/tools never treat them as markup.
    internal static readonly string[] EndTags =
    [
        "\u003c/redacted_thinking\u003e",
        "\u003c/think\u003e"
    ];

    internal static readonly string[] StartTags =
    [
        "\u003credacted_thinking\u003e",
        "\u003cthink\u003e"
    ];

    private readonly OpenAiCompatibleDialect _inner = new();

    public string Name => "embedded-thinking";

    public int Priority => 100;

    public bool CanHandle(JsonElement message)
    {
        if (!_inner.CanHandle(message))
        {
            return false;
        }

        // Peel tags whenever content embeds them — even if reasoning_content is also set —
        // otherwise the main assistant bubble keeps a duplicate of the thought body.
        return ContainsEndTag(_inner.ReadContent(message));
    }

    public string ReadContent(JsonElement message) => _inner.ReadContent(message);

    public string? ReadReasoning(JsonElement message) => _inner.ReadReasoning(message);

    public IEnumerable<ChatToolCallDraft> ReadToolCalls(JsonElement message) =>
        _inner.ReadToolCalls(message);

    public (string Content, string? Reasoning) Normalize(string content, string? reasoning)
    {
        var (peeledContent, peeledReasoning) = Peel(content);
        if (!string.IsNullOrWhiteSpace(reasoning))
        {
            // Dedicated field wins for ReasoningContent; still strip tags from the answer body.
            return (peeledContent, reasoning);
        }

        return (peeledContent, peeledReasoning);
    }

    public string? ReadReasoningDelta(JsonElement payload) => _inner.ReadReasoningDelta(payload);

    /// <summary>
    /// Splits <c>…thinking…&lt;/think&gt;answer</c> (optional start tag) into answer + reasoning.
    /// When no end tag is present, returns the original content unchanged.
    /// </summary>
    internal static (string Content, string? Reasoning) Peel(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return (content, null);
        }

        foreach (var endTag in EndTags)
        {
            var index = content.IndexOf(endTag, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            var thinking = content[..index].Trim();
            var answer = content[(index + endTag.Length)..].Trim();
            foreach (var startTag in StartTags)
            {
                if (thinking.StartsWith(startTag, StringComparison.OrdinalIgnoreCase))
                {
                    thinking = thinking[startTag.Length..].Trim();
                    break;
                }
            }

            return (answer, string.IsNullOrWhiteSpace(thinking) ? null : thinking);
        }

        return (content, null);
    }

    internal static bool ContainsEndTag(string content)
    {
        foreach (var endTag in EndTags)
        {
            if (content.IndexOf(endTag, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
