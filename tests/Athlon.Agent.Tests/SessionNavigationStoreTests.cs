using System.Linq;
using Athlon.Agent.App.Services;
using Athlon.Agent.Core;
using Athlon.Agent.Core.SessionEvents;

namespace Athlon.Agent.Tests;

public sealed class SessionNavigationStoreTests
{
    [Fact]
    public async Task LoadSessionAsync_UsesCachedSession()
    {
        var storage = new CapturingStorage();
        var session = AgentSession.Create("cached");
        storage.SessionToLoad = session;
        var store = new SessionNavigationStore(storage);

        var first = await store.LoadSnapshotAsync(session.Id);
        var second = await store.LoadSnapshotAsync(session.Id);

        Assert.Same(session, first!.Session);
        Assert.Same(session, second!.Session);
        Assert.Equal(1, storage.LoadSessionCount);
    }

    [Fact]
    public async Task LoadDisplayMessagesAsync_UsesCachedDisplayLog()
    {
        var storage = new CapturingStorage
        {
            DisplayMessagesToLoad =
            [
                ChatMessage.Create(MessageRole.User, "hello")
            ]
        };
        var store = new SessionNavigationStore(storage);

        storage.SessionToLoad = AgentSession.Create("session-1");

        var first = await store.LoadSnapshotAsync("session-1");
        var second = await store.LoadSnapshotAsync("session-1");

        Assert.Same(first!.DisplayMessages, second!.DisplayMessages);
        Assert.Equal(1, storage.LoadDisplayCount);
    }

    [Fact]
    public async Task ShouldPersistOnSwitchAsync_returns_false_for_empty_unsaved_session()
    {
        var storage = new CapturingStorage
        {
            SessionToLoad = null
        };
        var store = new SessionNavigationStore(storage);
        var session = AgentSession.Create("New Chat");

        Assert.False(await store.ShouldPersistOnSwitchAsync(session));
        Assert.Equal(1, storage.LoadSessionCount);
    }

    [Fact]
    public async Task ShouldPersistOnSwitchAsync_returns_true_for_empty_saved_session()
    {
        var storage = new CapturingStorage();
        var session = AgentSession.Create("New Chat");
        storage.SessionToLoad = session;
        var store = new SessionNavigationStore(storage);

        Assert.True(await store.ShouldPersistOnSwitchAsync(session));
    }

    [Fact]
    public async Task ShouldPersistOnSwitchAsync_returns_true_when_messages_present()
    {
        var storage = new CapturingStorage
        {
            SessionToLoad = null
        };
        var store = new SessionNavigationStore(storage);
        var session = AgentSession.Create("New Chat")
            .WithMessage(ChatMessage.Create(MessageRole.User, "hello"));

        Assert.True(await store.ShouldPersistOnSwitchAsync(session));
        Assert.Equal(0, storage.LoadSessionCount);
    }

    [Fact]
    public async Task SaveIfNotEmptyAsync_DerivesTitleAndInvalidatesCaches()
    {
        var storage = new CapturingStorage();
        var session = AgentSession.Create("New Chat")
            .WithMessage(ChatMessage.Create(MessageRole.User, "please summarize this session"));
        storage.SessionToLoad = session;
        storage.DisplayMessagesToLoad = session.Messages;
        var store = new SessionNavigationStore(storage);

        await store.LoadSnapshotAsync(session.Id);

        var saved = await store.SaveIfNotEmptyAsync(session);
        await store.LoadSnapshotAsync(session.Id);

        Assert.NotNull(saved);
        Assert.Equal("please summarize this session", saved!.Title);
        Assert.Equal(saved, storage.SavedSession);
        // The session object is kept for reuse, so returning to it skips the full reload; only the
        // display page is re-read (the transcript moved on).
        Assert.Equal(1, storage.LoadSessionCount);
        Assert.Equal(2, storage.LoadDisplayCount);
    }

    [Fact]
    public async Task LoadSnapshotAsync_returns_partial_session_when_metadata_is_available()
    {
        var hello = ChatMessage.Create(MessageRole.User, "hello");
        var storage = new CapturingStorage
        {
            SessionToLoad = AgentSession.Create("full").WithMessage(hello),
            DisplayMessagesToLoad = [hello],
            MetadataEntry = new SessionIndexEntry("partial", "Partial Title", "/tmp/partial", DateTimeOffset.UtcNow)
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync("partial");

        Assert.NotNull(snapshot);
        Assert.True(snapshot!.SessionIsPartial);
        Assert.Equal("Partial Title", snapshot.Session.Title);
        // The shell renders from the display page while the message list is still loading.
        Assert.Empty(snapshot.Session.Messages);
        Assert.Equal("hello", Assert.Single(snapshot.DisplayMessages).Content);
    }

    [Fact]
    public async Task LoadSnapshotAsync_falls_back_to_full_load_without_metadata()
    {
        var session = AgentSession.Create("no-fast-path")
            .WithMessage(ChatMessage.Create(MessageRole.User, "hello"));
        var storage = new CapturingStorage
        {
            SessionToLoad = session,
            MetadataEntry = null
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync(session.Id);

        Assert.NotNull(snapshot);
        Assert.False(snapshot!.SessionIsPartial);
        Assert.Same(session, snapshot.Session);
        Assert.Equal(1, storage.LoadSessionCount);
    }

    [Fact]
    public async Task LoadFullSessionAsync_reuses_the_in_flight_load()
    {
        var full = AgentSession.Create("full").WithMessage(
            ChatMessage.Create(MessageRole.User, "payload"));
        var storage = new CapturingStorage
        {
            SessionToLoad = full,
            MetadataEntry = new SessionIndexEntry("full", "Full", "/tmp/full", DateTimeOffset.UtcNow)
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync("full");
        var first = await store.LoadFullSessionAsync("full");
        var second = await store.LoadFullSessionAsync("full");

        Assert.True(snapshot!.SessionIsPartial);
        Assert.Same(full, first);
        Assert.Same(full, second);
        Assert.Equal(1, storage.LoadSessionCount);
    }

    [Fact]
    public async Task UpdateCachedSession_lets_the_next_snapshot_skip_the_full_reload()
    {
        var session = AgentSession.Create("cached");
        var storage = new CapturingStorage { SessionToLoad = session };
        var store = new SessionNavigationStore(storage);

        await store.LoadSnapshotAsync(session.Id);
        var updated = session.WithMessage(ChatMessage.Create(MessageRole.User, "new"));
        store.UpdateCachedSession(updated);

        var snapshot = await store.LoadSnapshotAsync(session.Id);

        Assert.Same(updated, snapshot!.Session);
        Assert.Equal(1, storage.LoadSessionCount);
    }

    [Fact]
    public async Task InvalidateDisplayPage_keeps_the_cached_session()
    {
        var session = AgentSession.Create("keep-session");
        var storage = new CapturingStorage { SessionToLoad = session };
        var store = new SessionNavigationStore(storage);

        await store.LoadSnapshotAsync(session.Id);
        store.InvalidateDisplayPage(session.Id);

        var snapshot = await store.LoadSnapshotAsync(session.Id);

        Assert.Same(session, snapshot!.Session);
        Assert.Equal(1, storage.LoadSessionCount);
        Assert.Equal(2, storage.LoadDisplayCount);
    }

    [Fact]
    public async Task Cache_EvictsLeastRecentlyUsedSession()
    {
        var storage = new CapturingStorage();
        var store = new SessionNavigationStore(storage, capacity: 2);

        foreach (var id in new[] { "one", "two", "one", "three", "two" })
        {
            storage.SessionToLoad = AgentSession.Create(id);
            await store.LoadSnapshotAsync(id);
        }

        Assert.Equal(4, storage.LoadSessionCount);
        Assert.Equal(4, storage.LoadDisplayCount);
    }

    [Fact]
    public async Task LoadSnapshotAsync_LoadsSessionAndDisplayInParallel()
    {
        var storage = new CapturingStorage
        {
            SessionToLoad = AgentSession.Create("parallel"),
            EnableParallelProbe = true
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync("parallel").WaitAsync(TimeSpan.FromSeconds(2));

        Assert.NotNull(snapshot);
        Assert.True(storage.SessionLoadStarted.Task.IsCompletedSuccessfully);
        Assert.True(storage.DisplayLoadStarted.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task LoadSnapshotAsync_UsesFirstPageSizeOfForty()
    {
        var messages = Enumerable.Range(0, 80)
            .Select(i => ChatMessage.Create(MessageRole.User, $"m{i}"))
            .ToArray();
        var storage = new CapturingStorage
        {
            SessionToLoad = AgentSession.Create("page-size"),
            DisplayMessagesToLoad = messages
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync("page-size");

        Assert.Equal(ConversationDisplayLimits.PageSize, storage.LastPageSize);
        Assert.Equal(ConversationDisplayLimits.PageSize, snapshot!.DisplayMessages.Count);
        Assert.Equal("m40", snapshot.DisplayMessages[0].Content);
        Assert.Equal("m79", snapshot.DisplayMessages[^1].Content);
    }

    [Fact]
    public async Task LoadSnapshotAsync_ExpandsActivitySourceWhenDisplayStartsMidTurn()
    {
        var user = ChatMessage.Create(MessageRole.User, "分析项目代码");
        var reads = Enumerable.Range(1, 45)
            .Select(i => ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    $"ToolCallId: call-{i}",
                    "Tool `file_read` succeeded.",
                    "",
                    $"Arguments: path = src/File{i}.cs",
                    $"Summary: Read src/File{i}.cs",
                    "",
                    "1|ok")))
            .ToArray();
        var assistant = ChatMessage.Create(MessageRole.Assistant, "报告");
        var all = new List<ChatMessage> { user };
        all.AddRange(reads);
        all.Add(assistant);

        var storage = new CapturingStorage
        {
            SessionToLoad = AgentSession.Create("mid-turn").WithMessages(all),
            DisplayMessagesToLoad = all
        };
        var store = new SessionNavigationStore(storage);

        var snapshot = await store.LoadSnapshotAsync("mid-turn");

        Assert.Equal(ConversationDisplayLimits.PageSize, snapshot!.DisplayMessages.Count);
        Assert.True(ConversationActivitySource.NeedsTurnStartBackfill(snapshot.DisplayMessages));
        Assert.False(ConversationActivitySource.NeedsTurnStartBackfill(snapshot.ActivitySource));
        Assert.Equal(MessageRole.User, snapshot.ActivitySource[0].Role);

        var display = snapshot.DisplayMessages
            .Select(message => new Athlon.Agent.App.ViewModels.ChatMessageViewModel(message))
            .ToList();
        var truncated = ChatEventSerializer.BuildReplayEvents(
            display,
            showToolCalls: false,
            activitySourceMessages: snapshot.DisplayMessages);
        var complete = ChatEventSerializer.BuildReplayEvents(
            display,
            showToolCalls: false,
            activitySourceMessages: snapshot.ActivitySource);

        static int ExploredCount(IReadOnlyList<string> events)
        {
            foreach (var json in events)
            {
                if (!json.Contains("TURN_ACTIVITY", StringComparison.Ordinal))
                {
                    continue;
                }

                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("exploredFileCount", out var count))
                {
                    return count.GetInt32();
                }
            }

            return 0;
        }

        Assert.Equal(45, ExploredCount(complete));
        Assert.True(ExploredCount(truncated) < ExploredCount(complete));
    }

    [Fact]
    public async Task LoadSnapshotAsync_EventBackedMidTurnPage_BackfillsUserFromHumanTrack()
    {
        var user = ChatMessage.Create(MessageRole.User, "分析项目代码");
        var reads = Enumerable.Range(1, 45)
            .Select(i => ChatMessage.Create(MessageRole.Tool, $"ToolCallId: call-{i}\nTool `file_read` succeeded."))
            .ToArray();
        var assistant = ChatMessage.Create(MessageRole.Assistant, "报告");
        var all = new List<ChatMessage> { user };
        all.AddRange(reads);
        all.Add(assistant);

        var session = AgentSession.Create("event-mid-turn").WithMessages(all);
        var events = new NullSessionEventStore();
        await events.LoadOrSynthesizeAsync(session.Id, all);
        var storage = new CapturingStorage
        {
            SessionToLoad = session,
            MetadataEntry = new SessionIndexEntry(
                session.Id,
                session.Title,
                "/tmp/" + session.Id,
                session.UpdatedAt,
                all.Count,
                null,
                null),
            DisplayMessagesToLoad = Array.Empty<ChatMessage>()
        };
        var store = new SessionNavigationStore(storage, eventStore: events);

        var snapshot = await store.LoadSnapshotAsync(session.Id);

        Assert.Equal(ConversationDisplayLimits.PageSize, snapshot!.DisplayMessages.Count);
        Assert.True(ConversationActivitySource.NeedsTurnStartBackfill(snapshot.DisplayMessages));
        Assert.False(ConversationActivitySource.NeedsTurnStartBackfill(snapshot.ActivitySource));
        Assert.Equal(user.Id, snapshot.ActivitySource[0].Id);
        Assert.Equal(0, storage.LoadDisplayCount);
    }

    [Fact]
    public async Task LoadOlderDisplayPageAsync_DefaultsToPageSizeForty()
    {
        var storage = new CapturingStorage
        {
            DisplayMessagesToLoad =
            [
                ChatMessage.Create(MessageRole.User, "a"),
                ChatMessage.Create(MessageRole.User, "b")
            ]
        };
        var store = new SessionNavigationStore(storage);
        var cursor = new ConversationDisplayCursor(0, Array.Empty<string>());

        await store.LoadOlderDisplayPageAsync("s1", cursor);

        Assert.Equal(ConversationDisplayLimits.PageSize, storage.LastPageSize);
    }

    private sealed class CapturingStorage : IFileStorageService
    {
        public string RootPath => "/tmp";
        public AgentSession? SessionToLoad { get; set; }
        public SessionIndexEntry? MetadataEntry { get; set; }
        public IReadOnlyList<ChatMessage> DisplayMessagesToLoad { get; set; } = Array.Empty<ChatMessage>();
        public AgentSession? SavedSession { get; private set; }
        public int LoadSessionCount { get; private set; }
        public int LoadDisplayCount { get; private set; }
        public int? LastPageSize { get; private set; }
        public bool EnableParallelProbe { get; init; }
        public TaskCompletionSource<bool> SessionLoadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> DisplayLoadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SaveSessionAsync(AgentSession session, CancellationToken cancellationToken = default)
        {
            SavedSession = session;
            SessionToLoad = session;
            return Task.CompletedTask;
        }

        public Task<SessionIndexEntry?> LoadSessionIndexEntryAsync(
            string sessionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(MetadataEntry);

        public async Task<AgentSession?> LoadSessionAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            LoadSessionCount++;
            if (EnableParallelProbe)
            {
                SessionLoadStarted.TrySetResult(true);
                await DisplayLoadStarted.Task.WaitAsync(cancellationToken);
            }

            return SessionToLoad;
        }

        public Task<IReadOnlyList<ChatMessage>> LoadConversationDisplayAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            LoadDisplayCount++;
            return Task.FromResult(DisplayMessagesToLoad);
        }

        public async Task<ConversationDisplayPage> LoadConversationDisplayPageAsync(
            string sessionId,
            ConversationDisplayCursor? cursor = null,
            int pageSize = ConversationDisplayLimits.PageSize,
            CancellationToken cancellationToken = default)
        {
            LastPageSize = pageSize;
            LoadDisplayCount++;
            if (EnableParallelProbe)
            {
                DisplayLoadStarted.TrySetResult(true);
                await SessionLoadStarted.Task.WaitAsync(cancellationToken);
            }

            var all = DisplayMessagesToLoad;
            var endExclusive = cursor is null
                ? all.Count
                : (int)Math.Clamp(cursor.ByteOffset, 0, all.Count);
            if (endExclusive <= 0 || all.Count == 0)
            {
                return new ConversationDisplayPage(Array.Empty<ChatMessage>(), null);
            }

            var start = Math.Max(0, endExclusive - pageSize);
            var page = all.Skip(start).Take(endExclusive - start).ToArray();
            ConversationDisplayCursor? older = start > 0
                ? new ConversationDisplayCursor(start, Array.Empty<string>())
                : null;
            return new ConversationDisplayPage(page, older);
        }

        public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveContextSummaryAsync(ContextSummary summary, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> SaveTranscriptAsync(string sessionId, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) => Task.FromResult("/tmp/t.jsonl");
        public Task<string> SaveEvictedToolResultAsync(string sessionId, string toolCallId, string content, CancellationToken cancellationToken = default) => Task.FromResult("/tmp/evicted.txt");
        public Task AppendConversationMessageAsync(string sessionId, ChatMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReplaceConversationDisplayAsync(string sessionId, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearConversationDisplayAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SessionIndexEntry>> ListSessionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SessionIndexEntry>>(Array.Empty<SessionIndexEntry>());
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AppSettings());
    }
}
