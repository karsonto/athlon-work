using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

/// <summary>
/// Sidebar rename semantics: the row must not show a new title until the host confirms the write,
/// and blank / unchanged drafts must never reach the persistence callback.
/// </summary>
public sealed class SessionHistoryRenameTests
{
    private static SessionHistoryItemViewModel CreateItem(
        Action<SessionHistoryItemViewModel>? renameSession,
        string title = "Old Title") =>
        new(
            new SessionIndexEntry("s1", title, "/sessions/s1", DateTimeOffset.UtcNow, 1),
            isActive: false,
            isRunning: false,
            stopSession: null,
            renameSession: renameSession);

    [Fact]
    public void TryCommitRename_reports_draft_and_keeps_title_until_confirmation()
    {
        SessionHistoryItemViewModel? captured = null;
        var item = CreateItem(vm => captured = vm);

        item.BeginRenameCommand.Execute(null);
        Assert.True(item.IsRenaming);
        Assert.Equal("Old Title", item.RenameDraft);

        item.RenameDraft = "  New Title  ";
        Assert.True(item.TryCommitRename());

        Assert.Same(item, captured);
        Assert.False(item.IsRenaming);
        // The row keeps the old title: only the host may apply the persisted value.
        Assert.Equal("Old Title", item.Title);
        Assert.Equal("New Title", captured!.RenameDraft.Trim());
    }

    [Fact]
    public void TryCommitRename_ignores_blank_and_unchanged_drafts()
    {
        var calls = 0;
        var item = CreateItem(_ => calls++);

        item.BeginRenameCommand.Execute(null);
        item.RenameDraft = "   ";
        Assert.False(item.TryCommitRename());

        item.BeginRenameCommand.Execute(null);
        item.RenameDraft = "Old Title";
        Assert.False(item.TryCommitRename());

        Assert.Equal(0, calls);
        Assert.Equal("Old Title", item.Title);
    }

    [Fact]
    public void ApplyTitle_updates_row_and_closes_editor()
    {
        var item = CreateItem(_ => { });

        item.BeginRenameCommand.Execute(null);
        item.ApplyTitle("Renamed");

        Assert.Equal("Renamed", item.Title);
        Assert.False(item.IsRenaming);
    }

    [Fact]
    public void ApplyTitle_ignores_blank_title()
    {
        var item = CreateItem(_ => { });

        item.ApplyTitle("   ");

        Assert.Equal("Old Title", item.Title);
    }

    [Fact]
    public void CanRename_is_false_without_a_rename_callback()
    {
        var item = CreateItem(renameSession: null);

        Assert.False(item.CanRename);
        Assert.False(item.BeginRenameCommand.CanExecute(null));
    }
}
