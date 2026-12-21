using System.IO;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.SessionEvents;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services;

public sealed record SessionForkMaterialization(
    AgentSession Session,
    IReadOnlyList<ImageAttachment> ComposerImages,
    IReadOnlyList<string> UnresolvedSummaryIds);

/// <summary>
/// Copies attachment files and evicted tool results into the forked session directory.
/// Expands Summary placeholders from the source session's compaction surface + transcripts
/// so the fork restores pre-compaction dialogue up to the fork point.
/// Seeds <c>events.jsonl</c> from the expanded prefix so the fork starts event-sourced.
/// Transcripts themselves are left behind so later messages from the original chat are not visible.
/// </summary>
public static class SessionForkFiles
{
    public static async Task<SessionForkMaterialization> MaterializeAsync(
        AgentSession source,
        SessionForkSlice slice,
        IAppPathProvider paths,
        IImageAttachmentStore images,
        ICompactionSurfaceStore? surfaceStore,
        IFileStorageService storage,
        ISessionEventStore? eventStore = null,
        CancellationToken cancellationToken = default)
    {
        var surfaces = surfaceStore is null
            ? Array.Empty<CompactionSurfaceRecord>()
            : await surfaceStore.LoadAsync(source.Id, cancellationToken).ConfigureAwait(false);
        var catalog = await storage.LoadTranscriptMessageCatalogAsync(source.Id, cancellationToken)
            .ConfigureAwait(false);
        var expanded = CompactionHistoryExpander.Expand(slice.Prefix, surfaces, catalog);

        var session = SessionFork.CreateSession(source, Array.Empty<ChatMessage>());
        var prefix = expanded.ExpandedMessages
            .Select(message => RewriteImages(message, source.Id, session.Id, paths, images))
            .ToArray();
        // Seed events first (source of truth), then set the Messages projection cache.
        if (prefix.Length > 0)
        {
            var store = eventStore ?? NullSessionEventStore.Instance;
            var seeded = SessionEventSynthesizer.FromMessages(prefix);
            await store.AppendManyAsync(session.Id, seeded, cancellationToken).ConfigureAwait(false);
            var projected = SurfaceProjector.ProjectModelSurface(
                await store.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false));
            session = session.WithMessages(projected.Count > 0 ? projected : prefix);
        }
        else
        {
            session = session.WithMessages(prefix);
        }

        CopyEvictedToolResults(source.Id, session.Id, SessionFork.ToolCallIds(prefix), paths);
        var composerImages = RewriteImageList(
            slice.ComposerMessage.ImageAttachments,
            source.Id,
            session.Id,
            paths,
            images);
        return new SessionForkMaterialization(
            session,
            composerImages ?? Array.Empty<ImageAttachment>(),
            expanded.UnresolvedSummaryIds);
    }

    private static void CopyEvictedToolResults(
        string sourceSessionId,
        string destinationSessionId,
        IReadOnlyList<string> toolCallIds,
        IAppPathProvider paths)
    {
        if (toolCallIds.Count == 0)
        {
            return;
        }

        var sourceDir = Path.GetFullPath(Path.Combine(paths.SessionsPath, sourceSessionId, "evicted"));
        var destinationDir = Path.GetFullPath(Path.Combine(paths.SessionsPath, destinationSessionId, "evicted"));
        foreach (var toolCallId in toolCallIds)
        {
            if (!IsSafeFileName(toolCallId))
            {
                continue;
            }

            var source = Path.GetFullPath(Path.Combine(sourceDir, toolCallId + ".txt"));
            if (!source.StartsWith(sourceDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(source))
            {
                continue;
            }

            Directory.CreateDirectory(destinationDir);
            var destination = Path.GetFullPath(Path.Combine(destinationDir, toolCallId + ".txt"));
            if (!destination.StartsWith(destinationDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(source, destination, overwrite: true);
        }
    }

    private static ChatMessage RewriteImages(
        ChatMessage message,
        string sourceSessionId,
        string destinationSessionId,
        IAppPathProvider paths,
        IImageAttachmentStore images)
    {
        var rewritten = RewriteImageList(message.ImageAttachments, sourceSessionId, destinationSessionId, paths, images);
        if (ReferenceEquals(rewritten, message.ImageAttachments) || rewritten is null)
        {
            return message;
        }

        return message with { ImageAttachments = rewritten };
    }

    private static IReadOnlyList<ImageAttachment>? RewriteImageList(
        IReadOnlyList<ImageAttachment>? attachments,
        string sourceSessionId,
        string destinationSessionId,
        IAppPathProvider paths,
        IImageAttachmentStore images)
    {
        if (attachments is not { Count: > 0 })
        {
            return attachments;
        }

        var changed = false;
        var rewritten = new ImageAttachment[attachments.Count];
        for (var index = 0; index < attachments.Count; index++)
        {
            rewritten[index] = CopySessionImage(attachments[index], sourceSessionId, destinationSessionId, paths, images);
            changed |= !ReferenceEquals(rewritten[index], attachments[index]);
        }

        return changed ? rewritten : attachments;
    }

    private static ImageAttachment CopySessionImage(
        ImageAttachment attachment,
        string sourceSessionId,
        string destinationSessionId,
        IAppPathProvider paths,
        IImageAttachmentStore images)
    {
        if (string.IsNullOrWhiteSpace(attachment.LocalPath) || !File.Exists(attachment.LocalPath))
        {
            return attachment;
        }

        var attachmentsRoot = Path.GetFullPath(Path.Combine(paths.SessionsPath, sourceSessionId, "attachments"));
        var fullPath = Path.GetFullPath(attachment.LocalPath);
        if (!fullPath.StartsWith(attachmentsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return attachment;
        }

        try
        {
            var saved = images.SaveFromFile(destinationSessionId, fullPath);
            return saved with { FileName = attachment.FileName };
        }
        catch (Exception)
        {
            return attachment;
        }
    }

    private static bool IsSafeFileName(string name) =>
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name is not "." and not "..";
}
