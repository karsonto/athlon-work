using System.Text;

namespace Athlon.Agent.Infrastructure.Chat;

/// <summary>
/// Routes streamed <c>delta.content</c> think blocks into the reasoning channel.
/// Supports <c>&lt;think&gt;…&lt;/think&gt;</c> and end-tag-only shapes. When the end tag
/// arrives in the same buffered window as the thinking text, the Thought body is not
/// emitted on the content channel; otherwise final Peel + UI finalize still strip it.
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
    private bool _holdAmbiguousOutside;

    /// <param name="holdAmbiguousOutside">
    /// When true (thinking enabled), Outside text is not painted as the answer until a
    /// think boundary is seen or the stream completes. Prevents end-tag-only models from
    /// streaming the Thought body into the normal bubble first.
    /// </param>
    public EmbeddedThinkingStreamSplitter(bool holdAmbiguousOutside = false)
    {
        _holdAmbiguousOutside = holdAmbiguousOutside;
    }

    /// <summary>
    /// Dedicated <c>reasoning_content</c> is already streaming; remaining content is the
    /// answer and must pass through Outside without holding.
    /// </summary>
    public void AllowOutsideAsContent() => _holdAmbiguousOutside = false;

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
                    var end = IndexOfAny(text, EmbeddedThinkingDialect.EndTags, out var endTag);

                    if (start >= 0 && (end < 0 || start < end))
                    {
                        if (start > 0)
                        {
                            onContent(text[..start]);
                        }

                        _hold.Remove(0, start + startTag!.Length);
                        _phase = Phase.Inside;
                        continue;
                    }

                    if (end >= 0)
                    {
                        // End tag without a prior start (common when reasoning_content already
                        // carried the Thought): do not paint the leading text as the answer.
                        var thinking = text[..end];
                        if (thinking.Length > 0)
                        {
                            onReasoning(thinking);
                        }

                        _hold.Remove(0, end + endTag!.Length);
                        _phase = Phase.After;
                        continue;
                    }

                    if (flush)
                    {
                        onContent(text);
                        _hold.Clear();
                        return;
                    }

                    if (_holdAmbiguousOutside)
                    {
                        // Keep the whole window until a tag arrives so Thought does not leak
                        // into the answer bubble chunk-by-chunk.
                        return;
                    }

                    var safe = text.Length - LongestPartialTagSuffix(text);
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
                        // Incomplete think block (idle timeout / truncated stream): keep it on
                        // the reasoning channel so it is not locked into the answer bubble.
                        if (text.Length > 0)
                        {
                            onReasoning(text);
                        }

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

    private static int LongestPartialEndSuffix(string text) =>
        LongestPartialSuffix(text, EmbeddedThinkingDialect.EndTags);

    private static int LongestPartialTagSuffix(string text)
    {
        var max = 0;
        ConsiderPartial(EmbeddedThinkingDialect.StartTags, text, ref max);
        ConsiderPartial(EmbeddedThinkingDialect.EndTags, text, ref max);
        return max;
    }

    private static int LongestPartialSuffix(string text, string[] tags)
    {
        var max = 0;
        ConsiderPartial(tags, text, ref max);
        return max;
    }

    private static void ConsiderPartial(string[] tags, string text, ref int max)
    {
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
    }
}
