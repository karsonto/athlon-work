using Athlon.Agent.App.Services;
using Athlon.Agent.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class SessionHistoryItemViewModel : ObservableObject
{
    private readonly Action<string>? _stopSession;
    private readonly Action<SessionHistoryItemViewModel>? _renameSession;
    private readonly int _messageCount;

    public SessionHistoryItemViewModel(
        SessionIndexEntry entry,
        bool isActive,
        bool isRunning,
        Action<string>? stopSession,
        Action<SessionHistoryItemViewModel>? renameSession = null)
    {
        Id = entry.Id;
        Title = string.IsNullOrWhiteSpace(entry.Title) ? "未命名 Agent" : entry.Title;
        UpdatedAt = entry.UpdatedAt;
        UpdatedAtText = AppTimeZone.ToChina(entry.UpdatedAt).ToString("MM-dd HH:mm");
        RelativeTimeText = FormatRelativeTime(entry.UpdatedAt);
        IsActive = isActive;
        IsRunning = isRunning;
        _stopSession = stopSession;
        _renameSession = renameSession;
        _messageCount = entry.MessageCount ?? SessionMetaReader.TryReadMessageCount(entry.Path);
    }

    public string Id { get; }

    [ObservableProperty]
    private string title;

    public DateTimeOffset UpdatedAt { get; }
    public string UpdatedAtText { get; }
    public string RelativeTimeText { get; }
    public bool IsActive { get; }

    [ObservableProperty]
    private bool isRunning;

    /// <summary>True while the sidebar row shows its inline rename text box.</summary>
    [ObservableProperty]
    private bool isRenaming;

    /// <summary>Draft text for the inline rename editor; reset from <see cref="Title"/> on begin.</summary>
    [ObservableProperty]
    private string renameDraft = string.Empty;

    public bool CanStop => IsRunning;

    /// <summary>Renaming is a title-only edit and stays available while the session is running.</summary>
    public bool CanRename => _renameSession is not null;

    /// <summary>Sidebar time column: always relative time (running uses spark, not this text).</summary>
    public string MetaText => RelativeTimeText;

    public string StatusText => IsRunning
        ? "生成中…"
        : _messageCount > 0
            ? $"已完成 • {_messageCount} 条消息"
            : UpdatedAtText;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopSession() => _stopSession?.Invoke(Id);

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void BeginRename()
    {
        RenameDraft = Title;
        IsRenaming = true;
    }

    /// <summary>
    /// Closes the editor and keeps the draft. The title only changes once the host confirms the
    /// rename through <see cref="ApplyTitle"/>, so a failed write leaves the row showing the old
    /// name instead of a title that never reached disk.
    /// </summary>
    public void CancelRename() => IsRenaming = false;

    /// <summary>Applies a confirmed title (from disk or a successful rename) to the row.</summary>
    public void ApplyTitle(string title)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
        }

        IsRenaming = false;
    }

    /// <summary>
    /// Raised by the bridge after the inline editor commits. The host persists the new title and
    /// calls back into <see cref="ApplyTitle"/>; <c>false</c> means "nothing to save".
    /// </summary>
    public bool TryCommitRename()
    {
        IsRenaming = false;
        var draft = RenameDraft?.Trim() ?? string.Empty;
        if (draft.Length == 0 || string.Equals(draft, Title, StringComparison.Ordinal))
        {
            return false;
        }

        _renameSession?.Invoke(this);
        return true;
    }

    internal static string FormatRelativeTime(DateTimeOffset updatedAt)
    {
        var elapsed = AppTimeZone.Now - AppTimeZone.ToChina(updatedAt);
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalMinutes < 1)
        {
            return "now";
        }

        if (elapsed.TotalHours < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalMinutes)}m";
        }

        if (elapsed.TotalDays < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalHours)}h";
        }

        if (elapsed.TotalDays < 30)
        {
            return $"{Math.Max(1, (int)elapsed.TotalDays)}d";
        }

        var months = Math.Max(1, (int)(elapsed.TotalDays / 30));
        return $"{months}mo";
    }
}
