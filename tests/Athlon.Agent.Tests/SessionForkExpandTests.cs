using Athlon.Agent.App.Services;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Storage;
using Athlon.Agent.Infrastructure.Storage.Repositories;

namespace Athlon.Agent.Tests;

public sealed class SessionForkExpandTests
{
    [Fact]
    public async Task MaterializeAsync_ExpandsSummaryFromSurfaceAndTranscript()
    {
        var root = Path.Combine(Path.GetTempPath(), "athlon-fork-expand", Guid.NewGuid().ToString("N"));
        var paths = new CompactionTests.TestAppPathProvider(root);
        paths.EnsureCreated();
        try
        {
            var runContext = new AgentRunContextAccessor();
            var sessionDirs = new SessionDirectoryService(paths, runContext);
            var surfaceStore = new CompactionSurfaceFileStore(sessionDirs);
            var storage = new FileStorageService(new NoOpLogger(), paths, new JsonFileStore(), runContext);
            var images = new ComposerTestFactory.StubImageAttachmentStore();

            var u1 = ChatMessage.CreateWithId("u1", MessageRole.User, "first");
            var a1 = ChatMessage.CreateWithId("a1", MessageRole.Assistant, "reply");
            var summary = ChatMessage.CreateWithId(
                "s1",
                MessageRole.Summary,
                ConversationCompactionDefaults.SummaryMessageMarker + "\nsummary");
            var audit = ChatMessage.CreateWithId("c1", MessageRole.Compaction, "audit");
            var forkUser = ChatMessage.CreateWithId("u2", MessageRole.User, "fork here");

            var source = AgentSession.Create("source-session")
                .WithMessages([audit, summary, forkUser]);

            await storage.SaveTranscriptAsync(
                source.Id,
                [u1, a1, forkUser],
                CancellationToken.None);

            await surfaceStore.AppendAsync(
                source.Id,
                new CompactionSurfaceRecord(
                    CompactionId: "cmp-1",
                    SummaryMessageId: "s1",
                    ShadowedMessageIds: ["u1", "a1"],
                    RetainedMessageIds: ["u2"],
                    TokensBefore: 100,
                    TokensAfter: 20,
                    RecordedAt: DateTimeOffset.UtcNow));

            var slice = SessionFork.TrySlice(source.Messages, forkUser.Id);
            Assert.NotNull(slice);

            var materialized = await SessionForkFiles.MaterializeAsync(
                source,
                slice,
                paths,
                images,
                surfaceStore,
                storage);

            Assert.Equal(["u1", "a1"], materialized.Session.Messages.Select(m => m.Id).ToArray());
            Assert.Empty(materialized.UnresolvedSummaryIds);
            Assert.Equal("fork here", slice.ComposerMessage.Content);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MaterializeAsync_KeepsSummary_WhenSurfaceMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "athlon-fork-expand", Guid.NewGuid().ToString("N"));
        var paths = new CompactionTests.TestAppPathProvider(root);
        paths.EnsureCreated();
        try
        {
            var storage = new FileStorageService(
                new NoOpLogger(),
                paths,
                new JsonFileStore(),
                new AgentRunContextAccessor());
            var images = new ComposerTestFactory.StubImageAttachmentStore();

            var summary = ChatMessage.CreateWithId(
                "s1",
                MessageRole.Summary,
                ConversationCompactionDefaults.SummaryMessageMarker + "\nsummary");
            var forkUser = ChatMessage.CreateWithId("u2", MessageRole.User, "fork here");
            var source = AgentSession.Create("source-no-surface").WithMessages([summary, forkUser]);

            var slice = SessionFork.TrySlice(source.Messages, forkUser.Id);
            Assert.NotNull(slice);

            var materialized = await SessionForkFiles.MaterializeAsync(
                source,
                slice,
                paths,
                images,
                surfaceStore: null,
                storage);

            Assert.Equal(["s1"], materialized.Session.Messages.Select(m => m.Id).ToArray());
            Assert.Equal(["s1"], materialized.UnresolvedSummaryIds);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
