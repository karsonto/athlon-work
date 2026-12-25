using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Persists per-session composer drafts and pending attachments under
/// <c>~/.athlon-agent/config/composer-ui-state.json</c>.
/// </summary>
public sealed class ComposerUiStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, SessionUiState> _sessions = new(StringComparer.Ordinal);

    public ComposerUiStateStore(IAppPathProvider paths)
        : this(Path.Combine(paths.ConfigPath, "composer-ui-state.json"))
    {
    }

    internal ComposerUiStateStore(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _path = path;
        Load();
    }

    public SessionUiState Get(string sessionId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(sessionId, out var state)
                ? state
                : SessionUiState.Empty;
        }
    }

    public void Save(string sessionId, SessionUiState state)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            if (state.IsEmptyState)
            {
                _sessions.Remove(sessionId);
            }
            else
            {
                _sessions[sessionId] = state;
            }

            Persist();
        }
    }

    public void Forget(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            if (_sessions.Remove(sessionId))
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

            var json = File.ReadAllText(_path);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, SessionUiState>>(json, JsonOptions);
            if (loaded is not null)
            {
                _sessions = new Dictionary<string, SessionUiState>(loaded, StringComparer.Ordinal);
            }
        }
        catch
        {
            _sessions = new Dictionary<string, SessionUiState>(StringComparer.Ordinal);
        }
    }

    private void Persist()
    {
        var json = JsonSerializer.Serialize(_sessions, JsonOptions);
        File.WriteAllText(_path, json);
    }

    public sealed class SessionUiState
    {
        public static SessionUiState Empty { get; } = new();

        public string Text { get; set; } = string.Empty;
        public List<ImageAttachment> Images { get; set; } = [];
        public List<string> DocumentPaths { get; set; } = [];

        [JsonIgnore]
        public bool IsEmptyState =>
            string.IsNullOrWhiteSpace(Text) && Images.Count == 0 && DocumentPaths.Count == 0;
    }
}
