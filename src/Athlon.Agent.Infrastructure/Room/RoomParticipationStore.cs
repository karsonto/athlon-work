using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Infrastructure.Room;

public sealed class RoomParticipationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _roomsRoot;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, RoomParticipationSettings> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public RoomParticipationStore(IAppPathProvider paths)
    {
        _roomsRoot = Path.Combine(paths.RootPath, "rooms");
        Directory.CreateDirectory(_roomsRoot);
    }

    public RoomParticipationSettings GetOrCreate(string roomId)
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
                    var loaded = JsonSerializer.Deserialize<RoomParticipationSettings>(
                        File.ReadAllText(path),
                        JsonOptions);
                    if (loaded is not null)
                    {
                        RoomParticipationSettings.Normalize(loaded);
                        _cache[roomId] = loaded;
                        return Clone(loaded);
                    }
                }
                catch
                {
                    // fall through
                }
            }

            var created = RoomParticipationSettings.CreateDefault();
            RoomParticipationSettings.Normalize(created);
            PersistUnlocked(roomId, created);
            _cache[roomId] = created;
            return Clone(created);
        }
    }

    public RoomParticipationSettings Save(string roomId, RoomParticipationSettings settings)
    {
        if (!RoomStore.IsSafeId(roomId))
        {
            throw new ArgumentException("Invalid room id.", nameof(roomId));
        }

        ArgumentNullException.ThrowIfNull(settings);
        RoomParticipationSettings.Normalize(settings);
        lock (_gate)
        {
            PersistUnlocked(roomId, settings);
            _cache[roomId] = Clone(settings);
            return Clone(settings);
        }
    }

    private string GetPath(string roomId) =>
        Path.Combine(_roomsRoot, roomId, "participation.json");

    private void PersistUnlocked(string roomId, RoomParticipationSettings settings)
    {
        var path = GetPath(roomId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, JsonOptions));
    }

    private static RoomParticipationSettings Clone(RoomParticipationSettings source) => new()
    {
        Mode = source.Mode,
        Proactivity = source.Proactivity,
        RequireMention = source.RequireMention,
        DebounceMs = source.DebounceMs,
        MinIntervalSeconds = source.MinIntervalSeconds,
        MaxReplyChars = source.MaxReplyChars,
        AllowHumor = source.AllowHumor,
        AutoSummarizeOnIdleMinutes = source.AutoSummarizeOnIdleMinutes,
        IdleSummarizeMinMessages = source.IdleSummarizeMinMessages
    };
}
