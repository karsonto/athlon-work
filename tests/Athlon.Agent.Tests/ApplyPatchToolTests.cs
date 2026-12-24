using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

public sealed class ApplyPatchToolTests
{
    [Fact]
    public async Task InvokeAsync_AppliesSingleFilePatch()
    {
        var env = await CreateEnvironmentAsync();
        await File.WriteAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt"), "alpha\nbeta\ngamma\n");

        try
        {
            var patch = """
                --- a/sample.txt
                +++ b/sample.txt
                @@ -2,1 +2,1 @@
                -beta
                +BRAVO
                """;

            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBRAVO\ngamma\n", await File.ReadAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt")));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_RejectsPatchOutsideWorkspace_WhenPathFilterUsed()
    {
        var env = await CreateEnvironmentAsync();
        var outsideFile = Path.Combine(env.OutsideRoot, "outside.txt");
        await File.WriteAllTextAsync(outsideFile, "x\n");
        var relativeOutside = Path.GetRelativePath(env.WorkspaceRoot, outsideFile).Replace('\\', '/');

        try
        {
            var patch = $"""
                --- a/{relativeOutside}
                +++ b/{relativeOutside}
                @@ -1,1 +1,1 @@
                -x
                +y
                """;

            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch,
                ["path"] = relativeOutside
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Outside workspace", result.Summary);
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_ReturnsFailure_WhenHunkDoesNotMatch()
    {
        var env = await CreateEnvironmentAsync();
        await File.WriteAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt"), "alpha\n");

        try
        {
            var patch = """
                --- a/sample.txt
                +++ b/sample.txt
                @@ -1,1 +1,1 @@
                -missing
                +beta
                """;

            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Patch failed", result.Summary);
            Assert.Equal("alpha\n", await File.ReadAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt")));
            Assert.Contains(env.Logger.Warnings, w => w.Contains("hunk_mismatch", StringComparison.Ordinal));
            var failed = Assert.Single(env.Sink.Events);
            Assert.Equal("tool.apply_patch_failed", failed.eventType);
            Assert.Contains("stage=hunk_mismatch", failed.message, StringComparison.Ordinal);
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AppliesPatchThatEndsWithNewline()
    {
        var env = await CreateEnvironmentAsync();
        await File.WriteAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt"), "alpha\nbeta\ngamma\n");

        try
        {
            var patch = """
                --- a/sample.txt
                +++ b/sample.txt
                @@ -2,1 +2,1 @@
                -beta
                +BRAVO
                """ + "\n";

            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBRAVO\ngamma\n", await File.ReadAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt")));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AppliesGitDiffWithTimestamps()
    {
        var env = await CreateEnvironmentAsync();
        var one = Path.Combine(env.WorkspaceRoot, "one.txt");
        var two = Path.Combine(env.WorkspaceRoot, "two.txt");
        await File.WriteAllTextAsync(one, "a\n");
        await File.WriteAllTextAsync(two, "b\n");
        const string stamp = "\t2024-01-01 00:00:00.000000000 +0000";
        var patch =
            "diff --git a/one.txt b/one.txt\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/one.txt" + stamp + "\n" +
            "+++ b/one.txt" + stamp + "\n" +
            "@@ -1 +1 @@\n" +
            "-a\n" +
            "+A\n" +
            "diff --git a/two.txt b/two.txt\n" +
            "index 3333333..4444444 100644\n" +
            "--- a/two.txt" + stamp + "\n" +
            "+++ b/two.txt" + stamp + "\n" +
            "@@ -1 +1 @@\n" +
            "-b\n" +
            "+B\n";

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("A\n", await File.ReadAllTextAsync(one));
            Assert.Equal("B\n", await File.ReadAllTextAsync(two));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_LeavesEarlierFileUntouched_WhenLaterHunkDoesNotMatch()
    {
        var env = await CreateEnvironmentAsync();
        var one = Path.Combine(env.WorkspaceRoot, "one.txt");
        var two = Path.Combine(env.WorkspaceRoot, "two.txt");
        await File.WriteAllTextAsync(one, "a\n");
        await File.WriteAllTextAsync(two, "b\n");
        var patch = """
            --- a/one.txt
            +++ b/one.txt
            @@ -1 +1 @@
            -a
            +A
            --- a/two.txt
            +++ b/two.txt
            @@ -1 +1 @@
            -missing
            +B
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Patch failed", result.Summary);
            Assert.Equal("a\n", await File.ReadAllTextAsync(one));
            Assert.Equal("b\n", await File.ReadAllTextAsync(two));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_RejectsContextOnlyPatch_AsInvalidAndPointsToReadTool()
    {
        var env = await CreateEnvironmentAsync();
        await File.WriteAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt"), "alpha\nbeta\ngamma\n");
        var patch = """
            *** Begin Patch
            *** Update File: sample.txt
             alpha
             beta
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Invalid patch", result.Summary);
            Assert.Contains("no changes", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("read tool", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_RejectsContextOnlyUnifiedDiff_AsInvalid()
    {
        var env = await CreateEnvironmentAsync();
        await File.WriteAllTextAsync(Path.Combine(env.WorkspaceRoot, "sample.txt"), "alpha\nbeta\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -1,2 +1,2 @@
             alpha
             beta
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Invalid patch", result.Summary);
            Assert.Contains("no changes", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_ReturnsFailure_WhenPatchDoesNotChangeFile()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -1,1 +1,1 @@
            -alpha
            +alpha
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("No-op", result.Summary);
            Assert.Contains("No-op: patch applied but file content unchanged", result.Error, StringComparison.Ordinal);
            Assert.Equal("alpha\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_RejectsFileHeaderWithoutHunks()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            index 111..222 100644
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Invalid patch", result.Summary);
            Assert.Contains("no @@ hunks", result.Error, StringComparison.Ordinal);
            Assert.Equal("alpha\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AcceptsCompactAndUnicodeMinusHunkHeaders()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@−2,1 +2,1@@
            -beta
            +BRAVO
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBRAVO\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_NormalizesMultiCrLineEndings_AndWritesCleanLf()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\r\r\r\r\nbeta\r\r\r\r\ngamma\r\r\r\r\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -2,1 +2,1 @@
            -beta
            +BRAVO
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBRAVO\ngamma\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_RejectsNewFilePatch_WhenTargetAlreadyExists()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "existing\n");
        var patch = """
            --- /dev/null
            +++ b/sample.txt
            @@ -0,0 +1,1 @@
            +new
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("File exists", result.Summary);
            Assert.Equal("existing\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_OmitsTrailingNewline_WhenPatchSaysSo()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -1,1 +1,1 @@
            -alpha
            +beta
            \ No newline at end of file
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("beta", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_PreservesCrLf()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\r\nbeta\r\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -2,1 +2,1 @@
            -beta
            +BRAVO
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\r\nBRAVO\r\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AppliesV4AUpdateUsingContextAnchor()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\nsecond\nalpha\nbeta\n");
        var patch = """
            *** Begin Patch
            *** Update File: sample.txt
            @@ second
             alpha
            -beta
            +BETA
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nbeta\nsecond\nalpha\nBETA\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AddsDeletesAndMovesFiles()
    {
        var env = await CreateEnvironmentAsync();
        var source = Path.Combine(env.WorkspaceRoot, "a.txt");
        var doomed = Path.Combine(env.WorkspaceRoot, "gone.txt");
        await File.WriteAllTextAsync(source, "alpha\n");
        await File.WriteAllTextAsync(doomed, "bye\n");
        var patch = """
            *** Begin Patch
            *** Add File: nested/new.txt
            +hello
            *** Delete File: gone.txt
            *** Update File: a.txt
            *** Move to: b.txt
            @@
            -alpha
            +beta
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("hello\n", await File.ReadAllTextAsync(Path.Combine(env.WorkspaceRoot, "nested", "new.txt")));
            Assert.False(File.Exists(doomed));
            Assert.False(File.Exists(source));
            Assert.Equal("beta\n", await File.ReadAllTextAsync(Path.Combine(env.WorkspaceRoot, "b.txt")));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AppendsAtEndOfFile()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\n");
        var patch = "*** Begin Patch\n*** Update File: sample.txt\n*** End of File\n-beta\n+BETA\n*** End Patch\n";

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBETA\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_KeepsDiskIndent_WhenContextWhitespaceDiffers()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        var original = "    keep\n    value = 1 \u2013 2;\n";
        await File.WriteAllTextAsync(path, original);
        var patch = "*** Begin Patch\n"
            + "*** Update File: sample.txt\n"
            + "@@\n"
            + "   keep\n"
            + "-    value = 1 - 2;\n"
            + "+    value = 3;\n"
            + "*** End Patch\n";

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("    keep\n    value = 3;\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_SucceedsWithoutWriting_WhenChangeIsAlreadyApplied()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nBRAVO\n");
        var before = File.GetLastWriteTimeUtc(path);
        var patch = """
            *** Begin Patch
            *** Update File: sample.txt
            @@
             alpha
            -beta
            +BRAVO
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("Already applied", result.Summary);
            Assert.Equal("alpha\nBRAVO\n", await File.ReadAllTextAsync(path));
            Assert.Equal(before, File.GetLastWriteTimeUtc(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_ReportsExpectedLines_WhenContextIsMissing()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\n");
        var patch = """
            *** Begin Patch
            *** Update File: sample.txt
            -missing
            +beta
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);
            Assert.Equal("Patch failed", result.Summary);
            Assert.Contains("Failed to find expected lines", result.Error, StringComparison.Ordinal);
            Assert.Contains("missing", result.Error, StringComparison.Ordinal);
            Assert.Equal("alpha\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_AppliesUnifiedDiff_WhenLineNumberIsWrong()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\ngamma\n");
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -80,1 +80,1 @@
            -beta
            +BRAVO
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\nBRAVO\ngamma\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public void TryParse_RejectsEmptyPatch()
    {
        Assert.False(UnifiedDiffParser.TryParse("   ", out _, out var error));
        Assert.Contains("empty", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_ReportsClosestFileLocation_WhenContextIsMissing()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\ngamma\ndelta\n");
        var patch = """
            *** Begin Patch
            *** Update File: sample.txt
             beta
            -BETA
            +bravo
             gamma
            *** End Patch
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.False(result.Succeeded);

            // Echoing only the expected lines left the caller unable to see why they did not match.
            // The report has to name the place in the file and show what the file actually says.
            Assert.Contains("Closest match is around line", result.Error, StringComparison.Ordinal);
            Assert.Contains("patch expects: BETA", result.Error, StringComparison.Ordinal);
            Assert.Contains("file has:      beta", result.Error, StringComparison.Ordinal);
            Assert.Equal("alpha\nbeta\ngamma\ndelta\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_TreatsBareBlankLineInHunkAsContext()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\n\nbeta\n");

        // The blank context line carries no leading space. It used to be dropped while parsing, so
        // the applier searched for a two-line block that the file no longer had in that shape.
        var patch = "*** Begin Patch\n"
            + "*** Update File: sample.txt\n"
            + " alpha\n"
            + "\n"
            + "-beta\n"
            + "+BETA\n"
            + "*** End Patch\n";

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal("alpha\n\nBETA\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    [Fact]
    public async Task InvokeAsync_TreatsLineRangeHunkHeaderAsPositionNotAnchor()
    {
        var env = await CreateEnvironmentAsync();
        var path = Path.Combine(env.WorkspaceRoot, "sample.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\ngamma\n");

        // A standard unified hunk header names a line range. Read as a text anchor it made the
        // applier search for the literal "-2,1 +2,1", which no file contains.
        var patch = """
            --- a/sample.txt
            +++ b/sample.txt
            @@ -2,1 +2,1 @@
             beta
            -gamma
            +GAMMA
            """;

        try
        {
            var result = await env.Tool.InvokeAsync(new ToolInvocation("apply_patch", new Dictionary<string, string>
            {
                ["patch"] = patch
            }));

            Assert.True(result.Succeeded, result.Error);
            Assert.DoesNotContain("Failed to find context", result.Error ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal("alpha\nbeta\nGAMMA\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            env.Dispose();
        }
    }

    private static async Task<TestEnvironment> CreateEnvironmentAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), $"athlon-patch-{Guid.NewGuid():N}");
        var workspaceRoot = Path.Combine(root, "workspace");
        var outsideRoot = Path.Combine(root, "outside");
        var appDataRoot = Path.Combine(root, ".athlon-agent");
        Directory.CreateDirectory(workspaceRoot);
        Directory.CreateDirectory(outsideRoot);
        Directory.CreateDirectory(appDataRoot);

        var context = new ActiveWorkspaceContext();
        context.SetWorkspace(workspaceRoot);
        var guard = new WorkspaceGuard(context, new AgentRunContextAccessor(), new AppSettings(), new TestPathProvider(appDataRoot));
        var audit = new AuditLogService(new TestPathProvider(appDataRoot), new JsonFileStore());
        var logger = new RecordingLogger();
        var sink = new RecordingDiagnosticSink();

        return new TestEnvironment(
            root,
            workspaceRoot,
            outsideRoot,
            new ApplyPatchTool(guard, audit, logger, sink),
            logger,
            sink);
    }

    private sealed record TestEnvironment(
        string Root,
        string WorkspaceRoot,
        string OutsideRoot,
        ApplyPatchTool Tool,
        RecordingLogger Logger,
        RecordingDiagnosticSink Sink)
    {
        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public List<string> Warnings { get; } = [];
        public List<string> Informations { get; } = [];

        public void Debug(string messageTemplate, params object[] values) { }

        public void Information(string messageTemplate, params object[] values) =>
            Informations.Add(string.Join("|", values.Select(v => v?.ToString() ?? "")));

        public void Warning(string messageTemplate, params object[] values) =>
            Warnings.Add(string.Join("|", values.Select(v => v?.ToString() ?? "")));

        public void Error(Exception exception, string messageTemplate, params object[] values) { }

        public IAppLogger ForContext(string sourceContext) => this;
    }

    private sealed class RecordingDiagnosticSink : Athlon.Agent.Core.RuntimeDiagnostics.IRuntimeDiagnosticEventSink
    {
        public List<Athlon.Agent.Core.RuntimeDiagnostics.RuntimeDiagnosticEvent> Events { get; } = [];

        public ValueTask EnqueueAsync(
            Athlon.Agent.Core.RuntimeDiagnostics.RuntimeDiagnosticEvent evt,
            CancellationToken cancellationToken = default)
        {
            Events.Add(evt);
            return ValueTask.CompletedTask;
        }

        public ValueTask FlushAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class TestPathProvider(string rootPath) : IAppPathProvider
    {
        public string RootPath { get; } = rootPath;
        public string ConfigPath => Path.Combine(rootPath, "config");
        public string SessionsPath => Path.Combine(rootPath, "sessions");
        public string AuditPath => Path.Combine(rootPath, "audit");
        public string LogsPath => Path.Combine(rootPath, "logs");
        public string CredentialsPath => Path.Combine(rootPath, "credentials");
        public string SkillsPath => Path.Combine(rootPath, "skills");

        public void EnsureCreated() => Directory.CreateDirectory(rootPath);

        public string ResolveSkillPath(string path) =>
            Path.IsPathRooted(path) ? path : Path.Combine(SkillsPath, path);
    }
}
