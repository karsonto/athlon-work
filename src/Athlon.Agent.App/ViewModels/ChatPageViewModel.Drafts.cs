using System.IO;
using Athlon.Agent.App.Services;
using Athlon.Agent.Core;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class ChatPageViewModel
{
    internal void PersistComposerUi(string sessionId)
    {
        _uiState.Save(sessionId, CaptureComposerUi());
    }

    internal void RestorePendingComposerUi(string sessionId)
    {
        ClearPendingComposerAttachments();
        var state = _uiState.Get(sessionId);
        if (state.Images.Count > 0)
        {
            AddPendingImages(state.Images);
        }

        foreach (var path in state.DocumentPaths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                AddPendingDocument(path);
            }
        }
    }

    public void ClearPendingComposerAttachments()
    {
        PendingImageAttachments.Clear();
        PendingDocumentAttachments.Clear();
        OnPendingImagesChanged();
        OnPendingDocumentsChanged();
    }

    public void RestoreTurnToComposer(ChatMessage userMessage)
    {
        ComposerText = userMessage.Content ?? string.Empty;
        ClearPendingComposerAttachments();
        if (userMessage.ImageAttachments is { Count: > 0 } images)
        {
            AddPendingImages(images);
        }

        RequestFocusComposer();
    }

    private ComposerUiStateStore.SessionUiState CaptureComposerUi() =>
        new()
        {
            Text = ComposerText ?? string.Empty,
            Images = PendingImageAttachments.Select(item => item.Attachment).ToList(),
            DocumentPaths = PendingDocumentAttachments.Select(item => item.FilePath).ToList()
        };
}
