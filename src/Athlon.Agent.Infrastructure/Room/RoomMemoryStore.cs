using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Infrastructure.Room;

public sealed class RoomMemoryStore
{
    private const int MaxPromptChars = 600;
    private const int MaxNotesChars = 200;
    private const int MaxOpenQuestions = 5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _roomsRoot;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, RoomMemorySnapshot> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public RoomMemoryStore(IAppPathProvider paths)
    {
        _roomsRoot = Path.Combine(paths.RootPath, "rooms");
        Directory.CreateDirectory(_roomsRoot);
    }

    public RoomMemorySnapshot GetOrCreate(string roomId)
    {
        if (!RoomStore.IsSafeId(roomId))
        {
            throw new ArgumentException("Invalid room id.", nameof(roomId));
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(roomId, out var cached))
            {
                return Clone(cached);
            }

            var path = GetPath(roomId);
            if (File.Exists(path))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<RoomMemorySnapshot>(
                        File.ReadAllText(path),
                        JsonOptions);
                    if (loaded is not null)
                    {
                        Normalize(loaded);
                        _cache[roomId] = loaded;
                        return Clone(loaded);
                    }
                }
                catch
                {
                    // fall through
                }
            }

            var created = new RoomMemorySnapshot();
            Normalize(created);
            PersistUnlocked(roomId, created);
            _cache[roomId] = created;
            return Clone(created);
        }
    }

    public RoomMemorySnapshot Save(string roomId, RoomMemorySnapshot snapshot)
    {
        if (!RoomStore.IsSafeId(roomId))
        {
            throw new ArgumentException("Invalid room id.", nameof(roomId));
        }

        ArgumentNullException.ThrowIfNull(snapshot);
        Normalize(snapshot);
        lock (_gate)
        {
            PersistUnlocked(roomId, snapshot);
            _cache[roomId] = Clone(snapshot);
            return Clone(snapshot);
        }
    }

    public RoomMemorySnapshot Clear(string roomId)
    {
        var empty = new RoomMemorySnapshot();
        return Save(roomId, empty);
    }

    public void TouchMember(string roomId, string senderId, string displayName, DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(senderId)
            || string.Equals(senderId, RoomAgentIds.SenderId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_gate)
        {
            var snap = LoadUnlocked(roomId);
            var card = snap.Members.FirstOrDefault(m =>
                string.Equals(m.SenderId, senderId, StringComparison.OrdinalIgnoreCase));
            if (card is null)
            {
                card = new RoomMemberCard { SenderId = senderId.Trim() };
                snap.Members.Add(card);
            }

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                card.DisplayName = displayName.Trim();
            }

            card.LastSeenAt = at ?? DateTimeOffset.UtcNow;
            Normalize(snap);
            PersistUnlocked(roomId, snap);
            _cache[roomId] = Clone(snap);
        }
    }

    /// <summary>Heuristic topic refresh after an agent turn (no model call).</summary>
    public void ApplyHeuristicTopicUpdate(
        string roomId,
        string? humanText,
        string? agentText,
        string? sourceMessageId,
        bool isSummarize)
    {
        lock (_gate)
        {
            var snap = LoadUnlocked(roomId);
            var topic = snap.Topic;
            topic.UpdatedAt = DateTimeOffset.UtcNow;
            if (!string.IsNullOrWhiteSpace(sourceMessageId))
            {
                topic.SourceMessageId = sourceMessageId;
            }

            var human = humanText?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(topic.Title) && human.Length > 0)
            {
                topic.Title = Truncate(human, 80);
            }

            if (human.Contains('？') || human.Contains('?'))
            {
                var q = Truncate(human, 120);
                if (!topic.OpenQuestions.Any(x =>
                        string.Equals(x, q, StringComparison.OrdinalIgnoreCase)))
                {
                    topic.OpenQuestions.Insert(0, q);
                }
            }

            if (isSummarize && !string.IsNullOrWhiteSpace(agentText))
            {
                topic.LastConsensus = Truncate(agentText.Trim(), 240);
                if (string.IsNullOrWhiteSpace(topic.Title))
                {
                    topic.Title = Truncate(agentText.Trim(), 80);
                }
            }

            Normalize(snap);
            PersistUnlocked(roomId, snap);
            _cache[roomId] = Clone(snap);
        }
    }

    public static string FormatForPrompt(RoomMemorySnapshot snapshot, int maxChars = MaxPromptChars)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.AppendLine("Room memory:");
        var title = snapshot.Topic.Title?.Trim();
        if (!string.IsNullOrWhiteSpace(title))
        {
            sb.Append("- Topic: ").AppendLine(title);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Topic.LastConsensus))
        {
            sb.Append("- Last consensus: ").AppendLine(Truncate(snapshot.Topic.LastConsensus, 160));
        }

        if (snapshot.Topic.OpenQuestions.Count > 0)
        {
            sb.Append("- Open: ")
                .AppendLine(string.Join(" | ", snapshot.Topic.OpenQuestions.Take(3).Select(q => Truncate(q, 80))));
        }

        if (snapshot.Members.Count > 0)
        {
            var members = snapshot.Members
                .OrderByDescending(m => m.LastSeenAt)
                .Take(8)
                .Select(m =>
                {
                    var name = string.IsNullOrWhiteSpace(m.DisplayName) ? m.SenderId : m.DisplayName;
                    return string.IsNullOrWhiteSpace(m.PreferredLanguage)
                        ? name
                        : $"{name} ({m.PreferredLanguage})";
                });
            sb.Append("- Members: ").AppendLine(string.Join(", ", members));
        }

        var text = sb.ToString().TrimEnd();
        return text.Length <= maxChars ? text : text[..maxChars] + "…";
    }

    private RoomMemorySnapshot LoadUnlocked(string roomId)
    {
        if (_cache.TryGetValue(roomId, out var cached))
        {
            return Clone(cached);
        }

        var path = GetPath(roomId);
        if (File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<RoomMemorySnapshot>(
                    File.ReadAllText(path),
                    JsonOptions);
                if (loaded is not null)
                {
                    Normalize(loaded);
                    _cache[roomId] = loaded;
                    return Clone(loaded);
                }
            }
            catch
            {
                // fall through
            }
        }

        var created = new RoomMemorySnapshot();
        Normalize(created);
        return created;
    }

    private string GetPath(string roomId) =>
        Path.Combine(_roomsRoot, roomId, "memory.json");

    private void PersistUnlocked(string roomId, RoomMemorySnapshot snapshot)
    {
        var path = GetPath(roomId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(snapshot, JsonOptions));
    }

    private static void Normalize(RoomMemorySnapshot snapshot)
    {
        snapshot.Topic ??= new RoomTopicState();
        snapshot.Members ??= new List<RoomMemberCard>();
        snapshot.Topic.OpenQuestions ??= new List<string>();
        snapshot.Topic.Title = Truncate(snapshot.Topic.Title?.Trim() ?? "", 120);
        snapshot.Topic.LastConsensus = Truncate(snapshot.Topic.LastConsensus?.Trim() ?? "", 400);
        snapshot.Topic.OpenQuestions = snapshot.Topic.OpenQuestions
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Select(q => Truncate(q.Trim(), 160))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxOpenQuestions)
            .ToList();

        foreach (var m in snapshot.Members)
        {
            m.SenderId = m.SenderId?.Trim() ?? "";
            m.DisplayName = m.DisplayName?.Trim() ?? "";
            m.RecentNotes = Truncate(m.RecentNotes?.Trim() ?? "", MaxNotesChars);
            m.PreferredLanguage = string.IsNullOrWhiteSpace(m.PreferredLanguage)
                ? null
                : m.PreferredLanguage.Trim();
        }

        snapshot.Members = snapshot.Members
            .Where(m => !string.IsNullOrWhiteSpace(m.SenderId))
            .GroupBy(m => m.SenderId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.LastSeenAt).First())
            .ToList();

        if (snapshot.Version < 1)
        {
            snapshot.Version = 1;
        }
    }

    private static RoomMemorySnapshot Clone(RoomMemorySnapshot source) => new()
    {
        Version = source.Version,
        Topic = new RoomTopicState
        {
            Title = source.Topic.Title,
            OpenQuestions = source.Topic.OpenQuestions.ToList(),
            LastConsensus = source.Topic.LastConsensus,
            UpdatedAt = source.Topic.UpdatedAt,
            SourceMessageId = source.Topic.SourceMessageId
        },
        Members = source.Members.Select(m => new RoomMemberCard
        {
            SenderId = m.SenderId,
            DisplayName = m.DisplayName,
            PreferredLanguage = m.PreferredLanguage,
            RecentNotes = m.RecentNotes,
            LastSeenAt = m.LastSeenAt
        }).ToList()
    };

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
        {
            return value;
        }

        return value[..max] + "…";
    }
}
