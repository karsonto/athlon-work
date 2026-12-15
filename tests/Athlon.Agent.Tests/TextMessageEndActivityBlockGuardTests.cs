using System.IO;

namespace Athlon.Agent.Tests;

/// <summary>
/// Contract: after sealing a text bubble, ActivityBlockIndex must advance so the next
/// tool fold sorts after the narration (interleaved timeline).
/// </summary>
public sealed class TextMessageEndActivityBlockGuardTests
{
    [Fact]
    public void TextMessageEnd_increments_activity_block_after_assistant_markdown()
    {
        var source = LocateStreamingSource();
        var endIdx = source.IndexOf(
            "streamEvent is AgentStreamEvent.TextMessageEnd",
            StringComparison.Ordinal);
        Assert.True(endIdx >= 0);

        var region = source[endIdx..];
        var applyIdx = region.IndexOf("ApplyAssistantMarkdownAsync", StringComparison.Ordinal);
        var bumpIdx = region.IndexOf(
            "_turnLifecycle.IncrementActivityBlock();",
            StringComparison.Ordinal);
        Assert.True(applyIdx >= 0, "TextMessageEnd must finalize the assistant bubble");
        Assert.True(bumpIdx > applyIdx, "Activity block must advance after the bubble seq is assigned");
    }

    private static string LocateStreamingSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "src",
                "Athlon.Agent.App",
                "Services",
                "SessionTurnUiController.Streaming.cs");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
        }

        throw new FileNotFoundException("SessionTurnUiController.Streaming.cs");
    }
}
