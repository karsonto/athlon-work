using System.IO;
using System.Text.Json;
using Athlon.Agent.App.Services;

namespace Athlon.Agent.Tests;

public sealed class SessionSnapshotProtocolTests
{
    [Fact]
    public void Switch_session_command_carries_session_revision_and_generation()
    {
        var json = ChatEventSerializer.SerializeSwitchSessionCommand("sess-42", "rev-abc", 9);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("switchSession", root.GetProperty("command").GetString());
        Assert.Equal("sess-42", root.GetProperty("sessionId").GetString());
        Assert.Equal("rev-abc", root.GetProperty("revision").GetString());
        Assert.Equal(9, root.GetProperty("renderGeneration").GetInt32());
    }

    [Fact]
    public void Switch_session_command_allows_paint_first_without_revision()
    {
        var json = ChatEventSerializer.SerializeSwitchSessionCommand("sess-42", revision: null, 9);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("switchSession", root.GetProperty("command").GetString());
        Assert.Equal("sess-42", root.GetProperty("sessionId").GetString());
        Assert.False(root.TryGetProperty("revision", out _));
        Assert.Equal(9, root.GetProperty("renderGeneration").GetInt32());
    }

    [Fact]
    public void Invalidate_session_command_carries_session_id()
    {
        var json = ChatEventSerializer.SerializeInvalidateSessionCommand("sess-42");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("invalidateSession", root.GetProperty("command").GetString());
        Assert.Equal("sess-42", root.GetProperty("sessionId").GetString());
    }

    [Fact]
    public void Replay_command_carries_revision_only_when_provided()
    {
        var withRevision = ChatEventSerializer.SerializeEventsCommand(
            "replay",
            Array.Empty<string>(),
            renderGeneration: 7,
            replayComplete: true,
            sessionId: "sess-1",
            revision: "rev-1");
        using var withDocument = JsonDocument.Parse(withRevision);
        Assert.Equal("rev-1", withDocument.RootElement.GetProperty("revision").GetString());
        Assert.True(withDocument.RootElement.GetProperty("replayComplete").GetBoolean());

        var withoutRevision = ChatEventSerializer.SerializeEventsCommand("append", Array.Empty<string>(), 7);
        using var withoutDocument = JsonDocument.Parse(withoutRevision);
        Assert.False(withoutDocument.RootElement.TryGetProperty("revision", out _));
    }

    [Fact]
    public void React_chat_source_handles_session_snapshot_and_streaming_protocol()
    {
        // Prefer source over the committed bundle so TS edits are caught before vite build.
        var surface = ReadChatSourceSurface();

        Assert.Contains("switchSession", surface, StringComparison.Ordinal);
        Assert.Contains("invalidateSession", surface, StringComparison.Ordinal);
        Assert.Contains("snapshotRestored", surface, StringComparison.Ordinal);
        Assert.Contains("snapshotMiss", surface, StringComparison.Ordinal);
        Assert.Contains("replayComplete", surface, StringComparison.Ordinal);
        Assert.Contains("ASSISTANT_STREAM_TEXT", surface, StringComparison.Ordinal);
        Assert.Contains("STATIC_ASSISTANT_HTML", surface, StringComparison.Ordinal);
    }

    private static string ReadChatSourceSurface()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var chatSrc = Path.Combine(dir.FullName, "web", "athlon-chat", "src");
            if (!Directory.Exists(chatSrc))
            {
                continue;
            }

            var parts = new List<string>();
            foreach (var file in Directory.EnumerateFiles(chatSrc, "*.ts*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}__tests__{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}test{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                parts.Add(File.ReadAllText(file));
            }

            if (parts.Count > 0)
            {
                return string.Join("\n", parts);
            }
        }

        // Fallback: committed bundle (CI without web sources checked out).
        return ReadChatAsset("chat-app.js");
    }

    private static string ReadChatAsset(string fileName)
    {
        var fromBase = Path.Combine(AppContext.BaseDirectory, "Assets", "Chat", fileName);
        if (File.Exists(fromBase))
            return File.ReadAllText(fromBase);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Athlon.Agent.App", "Assets", "Chat", fileName);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException($"Chat asset not found: {fileName}");
    }
}
