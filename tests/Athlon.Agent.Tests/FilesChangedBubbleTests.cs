using System.Text.Json;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.Streaming;

namespace Athlon.Agent.Tests;

public sealed class FilesChangedBubbleTests
{
    [Fact]
    public void BuildReplayEvents_without_activity_source_loses_files_changed_when_tools_folded()
    {
        var user = ChatMessage.Create(MessageRole.User, "edit it");
        var edit = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = server.ts",
                "Summary: Edited",
                "",
                "--- a/server.ts",
                "+++ b/server.ts",
                "@@ -1,1 +1,1 @@",
                "-a",
                "+b"));
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");

        var displayOnly = new List<ChatMessageViewModel>
        {
            new(user),
            new(assistant)
        };

        var withoutSource = ChatEventSerializer.BuildReplayEvents(displayOnly, showToolCalls: false);
        Assert.DoesNotContain(withoutSource, json => json.Contains("FILES_CHANGED", StringComparison.Ordinal));

        var withSource = ChatEventSerializer.BuildReplayEvents(
            displayOnly,
            showToolCalls: false,
            activitySourceMessages: [user, edit, assistant]);
        Assert.Contains(withSource, json => json.Contains("FILES_CHANGED", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildReplayEvents_renders_one_files_changed_card_per_turn()
    {
        // Two edits to different files in one turn collapse into one summary card anchored on the
        // user message, listed after the reply.
        var user = ChatMessage.Create(MessageRole.User, "edit two files");
        var edit1 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-a",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = a.ts",
                "Summary: Edited a.ts",
                "",
                "--- a/a.ts",
                "+++ b/a.ts",
                "@@ -1,1 +1,1 @@",
                "-old",
                "+new"));
        var edit2 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-b",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = b.ts",
                "Summary: Edited b.ts",
                "",
                "--- a/b.ts",
                "+++ b/b.ts",
                "@@ -1,1 +1,1 @@",
                "-one",
                "+two"));
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");

        var source = new List<ChatMessage> { user, edit1, edit2, assistant };
        var display = source.Select(message => new ChatMessageViewModel(message)).ToList();
        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: false, activitySourceMessages: source)
            .ToList();

        var fileEvents = events.Where(json => json.Contains("FILES_CHANGED", StringComparison.Ordinal)).ToList();
        var card = Assert.Single(fileEvents);
        using var doc = JsonDocument.Parse(card);
        Assert.Equal("files:" + user.Id, doc.RootElement.GetProperty("entryId").GetString());
        Assert.Equal(TimelineOrderPolicy.Files(1), doc.RootElement.GetProperty("seq").GetInt64());
        Assert.Equal(2, doc.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal("a.ts", doc.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal("b.ts", doc.RootElement.GetProperty("files")[1].GetProperty("path").GetString());

        var assistantHtml = Assert.Single(events, json => json.Contains("STATIC_ASSISTANT_HTML", StringComparison.Ordinal));
        Assert.True(
            events.IndexOf(assistantHtml) < events.IndexOf(card),
            "The summary card follows the reply.");
    }

    [Fact]
    public void SerializeFilesChanged_empty_list_emits_seal_payload()
    {
        var json = ChatEventSerializer.SerializeFilesChanged([], upsert: false);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal("FILES_CHANGED", doc.RootElement.GetProperty("type").GetString());
        Assert.False(doc.RootElement.GetProperty("upsert").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public void SerializeFilesChanged_emits_independent_files_changed_event()
    {
        var file = new ModifiedFileViewModel("src/App.tsx", "file_edit", ModifiedFileStatus.Succeeded);
        file.SetDiff(string.Join(
            "\n",
            "--- a/src/App.tsx",
            "+++ b/src/App.tsx",
            "@@ -1,1 +1,1 @@",
            "-old",
            "+new"));

        var json = ChatEventSerializer.SerializeFilesChanged([file]);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal("FILES_CHANGED", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal("src/App.tsx", doc.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("files")[0].GetProperty("added").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("files")[0].GetProperty("removed").GetInt32());
        // Diff lines stay in the C# Review cache — shipping them in the WebView event
        // blew past message size limits on multi-file Teams runs.
        Assert.False(doc.RootElement.GetProperty("files")[0].TryGetProperty("lines", out _));
    }

    [Fact]
    public void SerializeFilesChanged_marks_upsert_when_requested()
    {
        // The live files card upserts the current turn's cumulative list. Replay cards are not
        // upserts; both carry the same entryId, so the JS layer rewrites the entry in place rather
        // than stacking a second card.
        var file = new ModifiedFileViewModel("src/App.tsx", "file_edit", ModifiedFileStatus.Succeeded);

        var live = ChatEventSerializer.SerializeFilesChanged([file], upsert: true);
        using var liveDoc = JsonDocument.Parse(live);
        Assert.Equal("FILES_CHANGED", liveDoc.RootElement.GetProperty("type").GetString());
        Assert.True(liveDoc.RootElement.GetProperty("upsert").GetBoolean());

        var replay = ChatEventSerializer.SerializeFilesChanged([file]);
        using var replayDoc = JsonDocument.Parse(replay);
        Assert.False(replayDoc.RootElement.GetProperty("upsert").GetBoolean());
    }

    [Fact]
    public void BuildReplayEvents_emits_activity_and_independent_files_changed()
    {
        var user = ChatMessage.Create(MessageRole.User, "edit it");
        var edit = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = server.ts",
                "Summary: Edited server.ts (1 replacement(s))",
                "",
                "--- a/server.ts",
                "+++ b/server.ts",
                "@@ -1,1 +1,1 @@",
                "-a",
                "+b"));
        var read = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-2",
                "Tool `file_read` succeeded.",
                "",
                "Arguments: path = server.ts; start_line = 1; end_line = 20",
                "Summary: Read server.ts",
                "",
                "1|hello"));
        var list = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-3",
                "Tool `file_list` succeeded.",
                "",
                "Arguments: path = src",
                "Summary: Listed 4 entries",
                "",
                "a.cs"));
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");

        var display = new List<ChatMessageViewModel>
        {
            new(user),
            new(assistant)
        };
        var source = new List<ChatMessage> { user, edit, read, list, assistant };

        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: true, activitySourceMessages: source)
            .ToList();
        var activity = Assert.Single(events, json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal));
        var files = Assert.Single(events, json => json.Contains("FILES_CHANGED", StringComparison.Ordinal));
        var assistantHtml = Assert.Single(events, json => json.Contains("STATIC_ASSISTANT_HTML", StringComparison.Ordinal));

        Assert.True(
            events.IndexOf(activity) < events.IndexOf(assistantHtml),
            "Activity bubble should appear above the model text output.");
        Assert.True(
            events.IndexOf(assistantHtml) < events.IndexOf(files),
            "The turn summary card follows the reply.");

        using var activityDoc = JsonDocument.Parse(activity);
        Assert.Equal(0, activityDoc.RootElement.GetProperty("editedFileCount").GetInt32());
        Assert.Equal(2, activityDoc.RootElement.GetProperty("exploredFileCount").GetInt32());
        Assert.DoesNotContain(
            activityDoc.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "edited");

        using var filesDoc = JsonDocument.Parse(files);
        Assert.Equal(1, filesDoc.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal("server.ts", filesDoc.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void BuildReplayEvents_interleaves_activity_folds_with_assistant_bubbles()
    {
        var user = ChatMessage.Create(MessageRole.User, "analyze");
        var read1 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: c1",
                "Tool `file_read` succeeded.",
                "",
                "Arguments: path = a.ts",
                "Summary: Read a.ts",
                ""));
        var assistant1 = ChatMessage.Create(MessageRole.Assistant, "第一步");
        var read2 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: c2",
                "Tool `file_read` succeeded.",
                "",
                "Arguments: path = b.ts",
                "Summary: Read b.ts",
                ""));
        var assistant2 = ChatMessage.Create(MessageRole.Assistant, "第二步");

        var source = new List<ChatMessage> { user, read1, assistant1, read2, assistant2 };
        var display = source.Select(message => new ChatMessageViewModel(message)).ToList();
        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: false, activitySourceMessages: source)
            .ToList();

        // Each assistant reply is its own bubble, and the reads on either side of it collapse into
        // separate folds, so the turn alternates fold → bubble → fold → bubble.
        var orderedKinds = events
            .Where(json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal)
                || json.Contains("STATIC_ASSISTANT_HTML", StringComparison.Ordinal))
            .Select(json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal) ? "fold" : "reply")
            .ToList();
        Assert.Equal(["fold", "reply", "fold", "reply"], orderedKinds);

        var activities = events.Where(json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, activities.Count);
        var foldSeqs = activities
            .Select(json => JsonDocument.Parse(json).RootElement.GetProperty("seq").GetInt64())
            .ToList();
        Assert.True(foldSeqs[0] < foldSeqs[1]);

        using var firstFold = JsonDocument.Parse(activities[0]);
        Assert.Equal(1, firstFold.RootElement.GetProperty("exploredFileCount").GetInt32());
        Assert.Equal("activity:" + user.Id + ":0", firstFold.RootElement.GetProperty("entryId").GetString());
    }

    [Fact]
    public void BuildReplayEvents_merges_tool_activity_across_empty_assistant_frames()
    {
        var user = ChatMessage.Create(MessageRole.User, "explore");
        static ChatMessage Read(string id, string path) => ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                $"ToolCallId: {id}",
                "Tool `file_read` succeeded.",
                "",
                $"Arguments: path = {path}",
                $"Summary: Read {path}",
                ""));

        var empty = ChatMessage.Create(MessageRole.Assistant, "   ");
        var finalText = ChatMessage.Create(MessageRole.Assistant, "汇总完成");
        var source = new List<ChatMessage>
        {
            user,
            Read("c1", "a.ts"),
            empty,
            Read("c2", "b.ts"),
            Read("c3", "c.ts"),
            finalText
        };
        var display = source.Select(message => new ChatMessageViewModel(message)).ToList();
        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: false, activitySourceMessages: source)
            .ToList();

        var activities = events.Where(json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal)).ToList();
        Assert.Single(activities);
        using var doc = JsonDocument.Parse(activities[0]);
        Assert.Equal(3, doc.RootElement.GetProperty("exploredFileCount").GetInt32());
    }

    [Fact]
    public void TurnActivitySummaryBuilder_excludes_edits_from_activity()
    {
        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `file_write` succeeded.",
                    "",
                    "Arguments: path = a.ts; content = hello",
                    "Summary: Wrote 5 chars",
                    ""))),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c2",
                    "Tool `file_read` succeeded.",
                    "",
                    "Arguments: path = a.ts; start_line = 1; end_line = 5",
                    "Summary: Read a.ts",
                    ""))),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c3",
                    "Tool `grep_files` succeeded.",
                    "",
                    "Arguments: pattern = hello; path = .",
                    "Summary: Found 1",
                    "")))
        ]);

        Assert.NotNull(summary);
        Assert.Equal(0, summary!.EditedFileCount);
        Assert.Equal(1, summary.ExploredFileCount);
        Assert.Equal(1, summary.SearchCount);
        Assert.DoesNotContain(summary.Items, item => item.Kind == TurnActivityKind.Edited);
        Assert.Contains(summary.Items, item => item.Kind == TurnActivityKind.Read && item.Detail.Contains("L1-5", StringComparison.Ordinal));
        Assert.Contains(summary.Items, item => item.Kind == TurnActivityKind.Searched);
        Assert.All(
            summary.Items.Where(item => item.Kind != TurnActivityKind.Thought),
            item => Assert.Equal("succeeded", item.Status));
    }

    [Fact]
    public void SerializeTurnActivity_includes_item_status_labels()
    {
        var summary = new TurnActivitySummary
        {
            EditedFileCount = 0,
            ExploredFileCount = 1,
            SearchCount = 0,
            CommandCount = 0,
            ThoughtCount = 0,
            TotalAdded = 0,
            TotalRemoved = 0,
            Items =
            [
                new TurnActivityItem(TurnActivityKind.Read, "Read", "a.ts", "a.ts", Status: "succeeded"),
                new TurnActivityItem(TurnActivityKind.Explored, "Explored", "src", "src", Status: "failed")
            ]
        };

        var json = ChatEventSerializer.SerializeTurnActivity(summary);
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal("succeeded", items[0].GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(items[0].GetProperty("statusLabel").GetString()));
        Assert.Equal("failed", items[1].GetProperty("status").GetString());
    }

    [Fact]
    public void TurnActivitySummaryBuilder_includes_failed_tool_with_status()
    {
        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `file_read` failed.",
                    "",
                    "Arguments: path = missing.ts",
                    "Summary: File not found",
                    ""))),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c2",
                    "Tool `file_list` succeeded.",
                    "",
                    "Arguments: path = src",
                    "Summary: Listed 4 entries",
                    "",
                    "a.cs")))
        ]);

        Assert.NotNull(summary);
        Assert.Equal(1, summary!.ExploredFileCount);
        Assert.Contains(summary.Items, item => item.Kind == TurnActivityKind.Read && item.Status == "failed");
        Assert.Contains(summary.Items, item => item.Kind == TurnActivityKind.Explored && item.Status == "succeeded");
    }

    [Fact]
    public void TurnActivityClassifier_folds_computer_use_tools()
    {
        // cua used to keep a full tool card per step; it now folds like other tools.
        Assert.True(TurnActivityClassifier.IsActivityTool("cua"));
        Assert.True(TurnActivityClassifier.IsActivityTool("cua_get_api_reference"));
        Assert.True(TurnActivityClassifier.IsActivityTool("cua_reset"));
        Assert.False(TurnActivityClassifier.IsActivityTool("browser_screenshot"));
    }

    [Fact]
    public void TurnActivitySummaryBuilder_folds_execute_command_with_status()
    {
        Assert.True(TurnActivityClassifier.IsActivityTool("execute_command"));

        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `execute_command` failed.",
                    "",
                    "Arguments: command = Get-Content missing.txt",
                    "Summary: Command failed",
                    ""))),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c2",
                    "Tool `execute_command` succeeded.",
                    "",
                    "Arguments: command = Get-Content present.txt",
                    "Summary: Command succeeded",
                    "")))
        ]);

        Assert.NotNull(summary);
        Assert.Equal(2, summary!.CommandCount);
        Assert.Equal(2, summary.Items.Count(item => item.Kind == TurnActivityKind.Command));
        Assert.Contains(
            summary.Items,
            item => item.Status == "failed" && item.Detail.Contains("missing.txt", StringComparison.Ordinal));
        Assert.Contains(
            summary.Items,
            item => item.Status == "succeeded" && item.Detail.Contains("present.txt", StringComparison.Ordinal));
        Assert.All(
            summary.Items.Where(item => item.Kind == TurnActivityKind.Command),
            item =>
            {
                Assert.False(string.IsNullOrWhiteSpace(item.MessageId));
                Assert.False(string.IsNullOrWhiteSpace(item.ToolCallId));
            });
    }

    [Fact]
    public void TurnActivitySummaryBuilder_includes_reasoning_as_thought()
    {
        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Assistant,
                "done",
                reasoningContent: "先读文件，再改配置。")),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `file_read` succeeded.",
                    "",
                    "Arguments: path = a.ts; start_line = 1; end_line = 5",
                    "Summary: Read a.ts",
                    "")))
        ]);

        Assert.NotNull(summary);
        Assert.Equal(1, summary!.ThoughtCount);
        Assert.Equal(1, summary.ExploredFileCount);
        var thought = Assert.Single(summary.Items, item => item.Kind == TurnActivityKind.Thought);
        Assert.Equal("先读文件，再改配置。", thought.Body);
        Assert.Contains("先读文件", thought.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void OverlayLiveThought_keeps_replayed_file_count()
    {
        var replayed = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `file_read` succeeded.",
                    "",
                    "Arguments: path = a.ts",
                    "Summary: Read a.ts",
                    ""))),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c2",
                    "Tool `file_read` succeeded.",
                    "",
                    "Arguments: path = b.ts",
                    "Summary: Read b.ts",
                    "")))
        ]);
        var live = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Assistant,
                string.Empty,
                reasoningContent: "继续看调用链")),
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c2",
                    "Tool `file_read` succeeded.",
                    "",
                    "Arguments: path = b.ts",
                    "Summary: Read b.ts",
                    "")))
        ]);

        Assert.NotNull(replayed);
        Assert.NotNull(live);
        var merged = TurnActivitySummaryBuilder.OverlayLiveThought(replayed, live!);
        Assert.Equal(2, merged.ExploredFileCount);
        Assert.Equal(1, merged.ThoughtCount);
        Assert.Contains(merged.Items, item => item.Kind == TurnActivityKind.Thought);
    }

    [Fact]
    public void BuildReplayEvents_compaction_splits_files_changed_without_path_overlap()
    {
        var user = ChatMessage.Create(MessageRole.User, "edit");
        var edit1 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = a.java",
                "Summary: Edited",
                "",
                "--- a/a.java",
                "+++ b/a.java",
                "@@ -1,0 +1,1 @@",
                "+a"));
        var compaction = CompactionMessageContent.CreateCompactionMessage(
            CompactionMessageContent.CreateConversationCompact(
                1000, 500, 3, null, "summary", CompactionStrategy.ManualCompact));
        var edit2 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-2",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = b.java",
                "Summary: Edited",
                "",
                "--- a/b.java",
                "+++ b/b.java",
                "@@ -1,0 +1,1 @@",
                "+b"));
        var assistant = ChatMessage.Create(MessageRole.Assistant, "done");

        var display = new List<ChatMessageViewModel>
        {
            new(user),
            new(assistant)
        };
        var source = new List<ChatMessage> { user, edit1, compaction, edit2, assistant };

        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: false, activitySourceMessages: source)
            .ToList();
        var fileEvents = events.Where(json => json.Contains("FILES_CHANGED", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, fileEvents.Count);

        using var first = JsonDocument.Parse(fileEvents[0]);
        using var second = JsonDocument.Parse(fileEvents[1]);
        Assert.Equal("a.java", first.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal("b.java", second.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(1, first.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal(1, second.RootElement.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public void BuildReplayEvents_multi_turn_emits_independent_files_changed_in_order()
    {
        var user1 = ChatMessage.Create(MessageRole.User, "edit a");
        var edit1 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = a.ts",
                "Summary: Edited",
                "",
                "--- a/a.ts",
                "+++ b/a.ts",
                "@@ -1,1 +1,1 @@",
                "-old",
                "+new"));
        var assistant1 = ChatMessage.Create(MessageRole.Assistant, "done a");

        var user2 = ChatMessage.Create(MessageRole.User, "edit b");
        var edit2 = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-2",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = b.ts",
                "Summary: Edited",
                "",
                "--- a/b.ts",
                "+++ b/b.ts",
                "@@ -1,1 +1,1 @@",
                "-x",
                "+y"));
        var assistant2 = ChatMessage.Create(MessageRole.Assistant, "done b");

        var display = new List<ChatMessageViewModel>
        {
            new(user1),
            new(assistant1),
            new(user2),
            new(assistant2)
        };
        var source = new List<ChatMessage> { user1, edit1, assistant1, user2, edit2, assistant2 };

        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: false, activitySourceMessages: source)
            .ToList();

        var fileEvents = events.Where(json => json.Contains("FILES_CHANGED", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, fileEvents.Count);

        using var first = JsonDocument.Parse(fileEvents[0]);
        using var second = JsonDocument.Parse(fileEvents[1]);
        Assert.Equal("a.ts", first.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal("b.ts", second.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(1, first.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal(1, second.RootElement.GetProperty("files").GetArrayLength());

        var assistants = events.Where(json => json.Contains("STATIC_ASSISTANT_HTML", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, assistants.Count);

        // Each turn's summary card follows that turn's reply.
        Assert.True(events.IndexOf(assistants[0]) < events.IndexOf(fileEvents[0]));
        Assert.True(events.IndexOf(fileEvents[0]) < events.IndexOf(assistants[1]));
        Assert.True(events.IndexOf(assistants[1]) < events.IndexOf(fileEvents[1]));
    }

    [Fact]
    public void BuildReplayEvents_folds_reasoning_into_turn_activity()
    {
        var user = ChatMessage.Create(MessageRole.User, "think");
        var assistant = ChatMessage.Create(
            MessageRole.Assistant,
            "ok",
            reasoningContent: "需要改 server.ts");
        var edit = ChatMessage.Create(
            MessageRole.Tool,
            string.Join(
                Environment.NewLine,
                "ToolCallId: call-1",
                "Tool `file_edit` succeeded.",
                "",
                "Arguments: path = server.ts",
                "Summary: Edited server.ts (1 replacement(s))",
                "",
                "--- a/server.ts",
                "+++ b/server.ts",
                "@@ -1,1 +1,1 @@",
                "-a",
                "+b"));

        var display = new List<ChatMessageViewModel>
        {
            new(user),
            new(assistant)
        };
        var source = new List<ChatMessage> { user, edit, assistant };

        var events = ChatEventSerializer.BuildReplayEvents(display, showToolCalls: true, activitySourceMessages: source)
            .ToList();
        Assert.DoesNotContain(events, json => json.Contains("REASONING_MESSAGE", StringComparison.Ordinal));
        var activity = Assert.Single(events, json => json.Contains("TURN_ACTIVITY", StringComparison.Ordinal));
        var files = Assert.Single(events, json => json.Contains("FILES_CHANGED", StringComparison.Ordinal));
        var assistantHtml = Assert.Single(events, json => json.Contains("STATIC_ASSISTANT_HTML", StringComparison.Ordinal));
        Assert.True(events.IndexOf(activity) < events.IndexOf(assistantHtml));
        Assert.True(events.IndexOf(assistantHtml) < events.IndexOf(files));
        using var activityDoc = JsonDocument.Parse(activity);
        Assert.Equal(1, activityDoc.RootElement.GetProperty("thoughtCount").GetInt32());
        Assert.Equal(0, activityDoc.RootElement.GetProperty("editedFileCount").GetInt32());
        using var filesDoc = JsonDocument.Parse(files);
        Assert.Equal(1, filesDoc.RootElement.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public void SessionTurnActivityTracker_keeps_reasoning_across_a_segment_reset()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();

        var live = tracker.Snapshot();
        Assert.Null(live);
        Assert.False(tracker.HasSegmentContent);

        tracker.Process(new AgentStreamEvent.ReasoningMessageStart("r1", "reasoning"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageContent("r1", "先看一下"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageEnd("r1"));

        var thinking = tracker.Snapshot();
        Assert.NotNull(thinking);
        Assert.True(tracker.HasSegmentContent);
        Assert.Contains(thinking!.Items, item => item.Kind == TurnActivityKind.Thought && item.Body == "先看一下");

        // Sealing the segment starts a fresh fold; the cleared accumulator has no content.
        tracker.BeginSegment();
        Assert.False(tracker.HasSegmentContent);
        Assert.Null(tracker.Snapshot());
    }

    [Fact]
    public void SessionTurnActivityTracker_accumulates_live_thoughts()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ReasoningMessageStart("r1", "reasoning"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageContent("r1", "分析路径"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageEnd("r1"));

        var summary = tracker.Snapshot();
        Assert.NotNull(summary);
        Assert.Equal(1, summary!.ThoughtCount);
        Assert.Equal("分析路径", Assert.Single(summary.Items).Body);
        Assert.True(summary.DurationMs >= 0);
    }

    [Fact]
    public async Task SessionTurnActivityTracker_DurationMs_grows_until_BeginSegment_resets()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ReasoningMessageStart("r1", "reasoning"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageContent("r1", "hello"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageEnd("r1"));

        await Task.Delay(30);
        var first = tracker.Snapshot();
        Assert.NotNull(first);
        Assert.True(first!.DurationMs >= 20, $"expected DurationMs >= 20, got {first.DurationMs}");

        tracker.BeginSegment();
        tracker.Process(new AgentStreamEvent.ReasoningMessageStart("r2", "reasoning"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageContent("r2", "next"));
        tracker.Process(new AgentStreamEvent.ReasoningMessageEnd("r2"));

        var second = tracker.Snapshot();
        Assert.NotNull(second);
        Assert.True(second!.DurationMs < first.DurationMs + 15, $"segment reset expected; first={first.DurationMs}, second={second.DurationMs}");
    }

    [Fact]
    public void SerializeTurnActivity_includes_durationMs()
    {
        var summary = new TurnActivitySummary
        {
            EditedFileCount = 0,
            ExploredFileCount = 1,
            SearchCount = 0,
            CommandCount = 0,
            ThoughtCount = 0,
            TotalAdded = 0,
            TotalRemoved = 0,
            DurationMs = 1500,
            Items =
            [
                new TurnActivityItem(TurnActivityKind.Read, "Read", "a.ts", "a.ts", Status: "succeeded")
            ]
        };

        var json = ChatEventSerializer.SerializeTurnActivity(summary, upsert: false);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1500, doc.RootElement.GetProperty("durationMs").GetInt32());
        Assert.False(doc.RootElement.GetProperty("upsert").GetBoolean());
    }

    [Fact]
    public void SessionTurnActivityTracker_shows_in_progress_tools_before_result()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "file_read", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"path":"a.ts","start_line":1,"end_line":5}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallStart("c2", "execute_command", 1));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c2", """{"command":"Get-Content a.ts"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c2"));
        tracker.Process(new AgentStreamEvent.ToolCallStart("c3", "file_write", 2));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c3", """{"path":"b.ts","content":"x"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c3"));

        var summary = tracker.Snapshot();
        Assert.NotNull(summary);
        Assert.Contains(
            summary!.Items,
            item => item.Kind == TurnActivityKind.Read
                && item.Status == "running"
                && item.Verb == "Reading"
                && item.Detail.Contains("a.ts", StringComparison.Ordinal));
        Assert.Contains(
            summary.Items,
            item => item.Kind == TurnActivityKind.Command
                && item.Status == "running"
                && item.Verb == "Running"
                && item.Detail.Contains("Get-Content", StringComparison.Ordinal));
        Assert.Contains(
            summary.Items,
            item => item.Kind == TurnActivityKind.Edited
                && item.Status == "running"
                && item.Verb == "Writing"
                && item.Detail.Contains("b.ts", StringComparison.Ordinal)
                && item.Body is null);
        Assert.Equal(0, summary.ExploredFileCount);
    }

    [Fact]
    public void SessionTurnActivityTracker_in_progress_edit_omits_argument_body()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "file_edit", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs(
            "c1",
            """{"path":"a.cs","old_text":"huge-old","new_text":"huge-new"}"""));

        var item = Assert.Single(tracker.Snapshot()!.Items);
        Assert.Equal(TurnActivityKind.Edited, item.Kind);
        Assert.Equal("Writing", item.Verb);
        Assert.Contains("a.cs", item.Detail, StringComparison.Ordinal);
        Assert.Null(item.Body);
        Assert.DoesNotContain("huge-old", item.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("old_text", item.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionTurnActivityTracker_appends_execute_command_output_while_running()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "execute_command", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"command":"echo hi"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallOutput("c1", "hello\n"));
        tracker.Process(new AgentStreamEvent.ToolCallOutput("c1", "world\n"));

        var summary = tracker.Snapshot();
        var item = Assert.Single(summary!.Items, entry => entry.Kind == TurnActivityKind.Command);
        Assert.Contains("hello", item.Body, StringComparison.Ordinal);
        Assert.Contains("world", item.Body, StringComparison.Ordinal);
        Assert.Equal("running", item.Status);
    }

    [Fact]
    public void SessionTurnActivityTracker_ignores_output_for_non_command_tools()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "file_read", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"path":"a.ts"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallOutput("c1", "secret\n"));

        var summary = tracker.Snapshot();
        var item = Assert.Single(summary!.Items);
        Assert.DoesNotContain("secret", item.Body ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionTurnActivityTracker_command_result_replaces_live_output()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "execute_command", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"command":"echo hi"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallOutput("c1", "LIVE_ONLY\n"));
        tracker.Process(new AgentStreamEvent.ToolCallResult(
            "c1",
            string.Join(
                Environment.NewLine,
                "ToolCallId: c1",
                "Tool `execute_command` succeeded.",
                "",
                "Arguments: command = echo hi",
                "Summary: Command succeeded",
                "",
                "FINAL_OUTPUT"),
            "m1"));

        var summary = tracker.Snapshot();
        var item = Assert.Single(summary!.Items, entry => entry.Kind == TurnActivityKind.Command);
        Assert.Contains("FINAL_OUTPUT", item.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("LIVE_ONLY", item.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void TurnActivitySummaryBuilder_command_body_keeps_output_past_preview_limit()
    {
        var output = new string('x', 5_000);
        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `execute_command` succeeded.",
                    "",
                    "Arguments: command = echo",
                    "Summary: Command succeeded",
                    "",
                    output)))
        ]);

        var item = Assert.Single(summary!.Items, entry => entry.Kind == TurnActivityKind.Command);
        Assert.Contains(output, item.Body, StringComparison.Ordinal);
        Assert.True(item.Body!.Length > 4_096);

        var json = ChatEventSerializer.SerializeTurnActivity(summary);
        using var doc = JsonDocument.Parse(json);
        var serialized = doc.RootElement.GetProperty("items")[0];
        var body = serialized.GetProperty("body").GetString();
        Assert.Equal(item.Body, body);
        Assert.Equal("echo", serialized.GetProperty("command").GetString());
    }

    [Fact]
    public void TurnActivitySummaryBuilder_command_prefers_description_for_detail_and_keeps_full_command()
    {
        var summary = TurnActivitySummaryBuilder.Build(
        [
            new ChatMessageViewModel(ChatMessage.Create(
                MessageRole.Tool,
                string.Join(
                    Environment.NewLine,
                    "ToolCallId: c1",
                    "Tool `execute_command` succeeded.",
                    "",
                    "Arguments: description = 查看工作目录结构; command = ls -la /repo",
                    "Summary: Command succeeded",
                    "",
                    "total 16")))
        ]);

        var item = Assert.Single(summary!.Items, entry => entry.Kind == TurnActivityKind.Command);
        Assert.Equal("查看工作目录结构", item.Detail);
        Assert.Equal("ls -la /repo", item.Command);
        Assert.Contains("total 16", item.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionTurnActivityTracker_result_replaces_pending_and_drops_successful_edit()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "file_read", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"path":"a.ts"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallStart("c2", "file_write", 1));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c2", """{"path":"b.ts","content":"hi"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c2"));

        tracker.Process(new AgentStreamEvent.ToolCallResult(
            "c1",
            string.Join(
                Environment.NewLine,
                "ToolCallId: c1",
                "Tool `file_read` succeeded.",
                "",
                "Arguments: path = a.ts",
                "Summary: Read a.ts",
                ""),
            "m1"));
        tracker.Process(new AgentStreamEvent.ToolCallResult(
            "c2",
            string.Join(
                Environment.NewLine,
                "ToolCallId: c2",
                "Tool `file_write` succeeded.",
                "",
                "Arguments: path = b.ts; content = hi",
                "Summary: Wrote 2 chars",
                ""),
            "m2"));

        var summary = tracker.Snapshot();
        Assert.NotNull(summary);
        Assert.Contains(
            summary!.Items,
            item => item.Kind == TurnActivityKind.Read
                && item.Status == "succeeded"
                && item.Verb == "Read");
        Assert.DoesNotContain(summary.Items, item => item.Kind == TurnActivityKind.Edited);
        Assert.Equal(1, summary.ExploredFileCount);
    }

    [Fact]
    public void SessionTurnActivityTracker_keeps_failed_edit_in_activity()
    {
        var tracker = new SessionTurnActivityTracker();
        tracker.BeginTurn();
        tracker.Process(new AgentStreamEvent.ToolCallStart("c1", "file_write", 0));
        tracker.Process(new AgentStreamEvent.ToolCallArgs("c1", """{"path":"b.ts","content":"x"}"""));
        tracker.Process(new AgentStreamEvent.ToolCallEnd("c1"));
        tracker.Process(new AgentStreamEvent.ToolCallResult(
            "c1",
            string.Join(
                Environment.NewLine,
                "ToolCallId: c1",
                "Tool `file_write` failed.",
                "",
                "Arguments: path = b.ts",
                "Summary: Write failed",
                ""),
            "m1"));

        var summary = tracker.Snapshot();
        Assert.NotNull(summary);
        Assert.Contains(
            summary!.Items,
            item => item.Kind == TurnActivityKind.Edited
                && item.Status == "failed"
                && item.Detail.Contains("b.ts", StringComparison.Ordinal));
    }

    [Fact]
    public void TurnActivitySummaryBuilder_includes_in_progress_read_with_placeholder()
    {
        var pending = ChatMessageViewModel.CreatePendingTool(
            new AgentToolCall("c1", "file_read", ToolCallArguments.Empty));
        pending.ToolCallStatus = ToolCallDisplayStatus.Preparing;
        pending.IsToolRunning = false;

        var summary = TurnActivitySummaryBuilder.Build([pending]);
        Assert.NotNull(summary);
        var item = Assert.Single(summary!.Items);
        Assert.Equal(TurnActivityKind.Read, item.Kind);
        Assert.Equal("preparing", item.Status);
        Assert.Equal("Reading", item.Verb);
        Assert.Equal("…", item.Detail);
        Assert.Equal(0, summary.ExploredFileCount);
    }
}
