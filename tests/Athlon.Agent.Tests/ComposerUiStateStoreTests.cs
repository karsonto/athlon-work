using Athlon.Agent.App.Services;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class ComposerUiStateStoreTests
{
    [Fact]
    public void SaveAndGet_RoundTripsDraftAndAttachments()
    {
        var path = Path.Combine(Path.GetTempPath(), "athlon-ui-" + Guid.NewGuid().ToString("N"), "composer-ui-state.json");
        var store = new ComposerUiStateStore(path);
        store.Save("s1", new ComposerUiStateStore.SessionUiState
        {
            Text = "hello",
            Images = [new ImageAttachment("a.png", "image/png", DataUrl: "data:image/png;base64,xx")],
            DocumentPaths = [@"C:\tmp\note.md"]
        });

        var loaded = new ComposerUiStateStore(path).Get("s1");
        Assert.Equal("hello", loaded.Text);
        Assert.Single(loaded.Images);
        Assert.Equal("a.png", loaded.Images[0].FileName);
        Assert.Equal([@"C:\tmp\note.md"], loaded.DocumentPaths);
    }

    [Fact]
    public void SaveEmpty_ForgetsSession()
    {
        var path = Path.Combine(Path.GetTempPath(), "athlon-ui-" + Guid.NewGuid().ToString("N"), "composer-ui-state.json");
        var store = new ComposerUiStateStore(path);
        store.Save("s1", new ComposerUiStateStore.SessionUiState { Text = "keep" });
        store.Save("s1", ComposerUiStateStore.SessionUiState.Empty);
        Assert.True(store.Get("s1").IsEmptyState);
    }
}
