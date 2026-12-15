using System.Text;

namespace Athlon.Agent.Infrastructure.Chat;

/// <summary>
/// Routes streamed <c>delta.content</c> that opens with a think / redacted_thinking start tag
/// into the reasoning channel until the matching end tag, then emits the remainder as answer text.
/// Chunks that never open a think block pass through as content (final <see cref="EmbeddedThinkingDialect.Peel"/>
/// still cleans end-tag-only shapes after the stream completes).
/// </summary>
internal sealed class EmbeddedThinkingStreamSplitter
{
    private enum Phase
    {
        Outside,
        Inside,
        After
    }

    private readonly StringBuilder _hold = new();
    private Phase _phase = Phase.Outside;

    public void Push(string chunk, Action<string> onContent, Action<string> onReasoning)
    {
        if (string.IsNullOrEmpty(chunk))
        {
            return;
        }

        _hold.Append(chunk);
        Drain(onContent, onReasoning, flush: false);
    }

    public void Complete(Action<string> onContent, Action<string> onReasoning) =>
        Drain(onContent, onReasoning, flush: true);

    private void Drain(Action<string> onContent, Action<string> onReasoning, bool flush)
    {
        while (_hold.Length > 0)
        {
            var text = _hold.ToString();
            switch (_phase)
            {
                case Phase.Outside:
                {
                    var start = IndexOfAny(text, EmbeddedThinkingDialect.StartTags, out var startTag);
                    if (start >= 0)
                    {
                        if (start > 0)
                        {
                            onContent(text[..start]);
                        }

                        _hold.Remove(0, start + startTag!.Length);
                        _phase = Phase.Inside;
                        continue;
                    }

                    if (flush)
                    {
                        onContent(text);
                        _hold.Clear();
                        return;
                    }

                    var safe = text.Length - LongestPartialStartSuffix(text);
                    if (safe > 0)
                    {
                        onContent(text[..safe]);
                        _hold.Remove(0, safe);
                    }

                    return;
                }
                case Phase.Inside:
                {
                    var end = IndexOfAny(text, EmbeddedThinkingDialect.EndTags, out var endTag);
                    if (end >= 0)
                    {
                        if (end > 0)
                        {
                            onReasoning(text[..end]);
                        }

                        _hold.Remove(0, end + endTag!.Length);
                        _phase = Phase.After;
                        continue;
                    }

                    if (flush)
                    {
                        // Unclosed think block — surface as content so the user still sees it.
                        onContent(text);
                        _hold.Clear();
                        _phase = Phase.After;
                        return;
                    }

                    var safe = text.Length - LongestPartialEndSuffix(text);
                    if (safe > 0)
                    {
                        onReasoning(text[..safe]);
                        _hold.Remove(0, safe);
                    }

                    return;
                }
                case Phase.After:
                    onContent(text);
                    _hold.Clear();
                    return;
            }
        }
    }

    private static int IndexOfAny(string text, string[] tags, out string? matched)
    {
        matched = null;
        var best = -1;
        foreach (var tag in tags)
        {
            var index = text.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            if (best < 0 || index < best)
            {
                best = index;
                matched = tag;
            }
        }

        return best;
    }

    private static int LongestPartialStartSuffix(string text) =>
        LongestPartialSuffix(text, EmbeddedThinkingDialect.StartTags);

    private static int LongestPartialEndSuffix(string text) =>
        LongestPartialSuffix(text, EmbeddedThinkingDialect.EndTags);

    private static int LongestPartialSuffix(string text, string[] tags)
    {
        var max = 0;
        foreach (var tag in tags)
        {
            var limit = Math.Min(tag.Length - 1, text.Length);
            for (var len = limit; len >= 1; len--)
            {
                if (tag.StartsWith(text[^len..], StringComparison.OrdinalIgnoreCase))
                {
                    max = Math.Max(max, len);
                    break;
                }
            }
        }

        return max;
    }
}
