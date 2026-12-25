using System.IO;
using System.Text.Json;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services;

/// <summary>Persists sidebar pin order for chat sessions.</summary>
public sealed class SessionPinStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _path;
    private readonly object _gate = new();
    private List<string> _pinned = [];

    public SessionPinStore(IAppPathProvider paths)
        : this(Path.Combine(paths.ConfigPath, "session-pins.json"))
    {
    }

    internal SessionPinStore(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _path = path;
        Load();
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
        {
            return _pinned.ToArray();
        }
    }

    public bool IsPinned(string sessionId)
    {
        lock (_gate)
        {
            return _pinned.Contains(sessionId, StringComparer.Ordinal);
        }
    }

    public bool Toggle(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        lock (_gate)
        {
            var index = _pinned.FindIndex(id => string.Equals(id, sessionId, StringComparison.Ordinal));
            if (index >= 0)
            {
                _pinned.RemoveAt(index);
                Persist();
                return false;
            }

            _pinned.Insert(0, sessionId);
            Persist();
            return true;
        }
    }

    public void Forget(string sessionId)
    {
        lock (_gate)
        {
            if (_pinned.RemoveAll(id => string.Equals(id, sessionId, StringComparison.Ordinal)) > 0)
            {
                Persist();
            }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var loaded = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path), JsonOptions);
            if (loaded is not null)
            {
                _pinned = loaded.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
            }
        }
        catch
        {
            _pinned = [];
        }
    }

    private void Persist() => File.WriteAllText(_path, JsonSerializer.Serialize(_pinned, JsonOptions));
}
