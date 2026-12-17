namespace Athlon.Agent.Infrastructure.Room;

/// <summary>Shared @DisplayName → senderId resolver for human posts and agent replies.</summary>
public static class RoomMentionResolver
{
    public static List<string> Resolve(
        string? text,
        IEnumerable<(string SenderId, string DisplayName)> members)
    {
        var byId = members
            .Where(m => !string.IsNullOrWhiteSpace(m.SenderId)
                        && !string.Equals(m.SenderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.SenderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.First(),
                StringComparer.OrdinalIgnoreCase);

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text) || byId.Count == 0)
        {
            return result.Count == 0 ? new List<string>() : result.ToList();
        }

        foreach (var member in byId.Values
                     .Where(m => !string.IsNullOrWhiteSpace(m.DisplayName))
                     .OrderByDescending(m => m.DisplayName.Trim().Length))
        {
            var token = "@" + member.DisplayName.Trim();
            if (ContainsMentionToken(text, token))
            {
                result.Add(member.SenderId);
            }
        }

        return result.Count == 0 ? new List<string>() : result.ToList();
    }

    public static bool ContainsMentionToken(string text, string token)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token))
        {
            return false;
        }

        var start = 0;
        while (start <= text.Length - token.Length)
        {
            var index = text.IndexOf(token, start, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            var beforeOk = index == 0 || char.IsWhiteSpace(text[index - 1]);
            var afterIndex = index + token.Length;
            var afterOk = afterIndex >= text.Length
                          || char.IsWhiteSpace(text[afterIndex])
                          || IsMentionTrailingPunctuation(text[afterIndex]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            start = index + 1;
        }

        return false;
    }

    public static bool IsMentionTrailingPunctuation(char c) =>
        c is ',' or '.' or '!' or '?' or ';' or ':' or '，' or '。' or '！' or '？' or '；' or '：';
}
