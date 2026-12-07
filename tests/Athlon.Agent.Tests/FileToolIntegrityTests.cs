using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

/// <summary>
/// file_edit / file_write / apply_patch must never report success while corrupting or skipping
/// content: encodings, line endings, symlinks, permissions and patch semantics.
/// </summary>
public sealed class FileToolIntegrityTests : IDisposable
{
    private static readonly Encoding Gbk;

    private readonly string _root;
    private readonly string _workspace;
    private readonly FileEditTool _edit;
    private readonly FileWriteTool _write;
    private readonly ApplyPatchTool _patch;

    static FileToolIntegrityTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gbk = Encoding.GetEncoding(936);
    }

    public FileToolIntegrityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "athlon-integrity-" + Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_root, "workspace");
        var appData = Path.Combine(_root, ".athlon-agent");
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(appData);
        var context = new ActiveWorkspaceContext();
        context.SetWorkspace(_workspace);
        var paths = new TestPathProvider(appData);
        var guard = new WorkspaceGuard(context, new AgentRunContextAccessor(), new AppSettings(), paths);
        var audit = new AuditLogService(paths, new JsonFileStore());
        _edit = new FileEditTool(guard, audit);
        _write = new FileWriteTool(guard, audit);
        _patch = new ApplyPatchTool(guard, audit, new NoOpLogger());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Edit_gbk_file_keeps_untouched_bytes()
    {
        var file = Workspace("gbk.properties");
        File.WriteAllBytes(file, Gbk.GetBytes("标题=你好\nkey=old\n"));

        var result = await Edit("gbk.properties", "key=old", "key=new");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Gbk.GetBytes("标题=你好\nkey=new\n"), File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Edit_keeps_utf8_bom()
    {
        var file = Workspace("bom.cs");
        File.WriteAllText(file, "// 中文\nint x;\n", new UTF8Encoding(true));

        var result = await Edit("bom.cs", "int x;", "int y;");

        Assert.True(result.Succeeded, result.Error);
        var bytes = File.ReadAllBytes(file);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal("// 中文\nint y;\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public async Task Edit_refuses_binary_file_and_leaves_it_untouched()
    {
        var file = Workspace("data.bin");
        byte[] original = [0x61, 0x00, 0x62, 0x0A];
        File.WriteAllBytes(file, original);

        var result = await Edit("data.bin", "a", "z");

        Assert.False(result.Succeeded);
        Assert.Equal("Unsupported file encoding", result.Summary);
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Edit_writes_multiline_new_text_with_file_crlf()
    {
        var file = Workspace("crlf.txt");
        File.WriteAllText(file, "alpha\r\nbeta\r\ngamma\r\n");

        var result = await Edit("crlf.txt", "beta", "beta1\nbeta2");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("alpha\r\nbeta1\r\nbeta2\r\ngamma\r\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Edit_lf_normalized_match_keeps_other_line_endings()
    {
        var file = Workspace("mixed.txt");
        File.WriteAllText(file, "a\r\nb\nc\r\nd\n");

        var result = await Edit("mixed.txt", "a\nb\nc", "A\nB\nC");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("A\nB\nC\r\nd\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Edit_missing_file_reports_relative_path()
    {
        var result = await Edit("nope/missing.txt", "a", "b");

        Assert.False(result.Succeeded);
        Assert.Contains("nope/missing.txt", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(_workspace, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_through_symlink_updates_target_and_keeps_link()
    {
        var target = Workspace("real.txt");
        File.WriteAllText(target, "hello\n");
        var link = Workspace("link.txt");
        if (!TryCreateSymlink(link, target))
        {
            return;
        }

        var result = await Edit("link.txt", "hello", "bye");

        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Equal("bye\n", File.ReadAllText(target));
    }

    [Fact]
    public async Task Edit_refuses_symlink_pointing_outside_workspace()
    {
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "secret\n");
        var link = Workspace("escape.txt");
        if (!TryCreateSymlink(link, outside))
        {
            return;
        }

        var result = await Edit("escape.txt", "secret", "pwned");

        Assert.False(result.Succeeded);
        Assert.Equal("secret\n", File.ReadAllText(outside));
    }

    [Fact]
    public async Task Edit_keeps_unix_executable_bit()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var file = Workspace("run.sh");
        File.WriteAllText(file, "echo a\n");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(file, mode);

        var result = await Edit("run.sh", "echo a", "echo b");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(mode, File.GetUnixFileMode(file));
    }

    [Fact]
    public async Task Write_overwrite_keeps_existing_encoding()
    {
        var bom = Workspace("bom.txt");
        File.WriteAllText(bom, "old\n", new UTF8Encoding(true));
        var gbk = Workspace("gbk.txt");
        File.WriteAllBytes(gbk, Gbk.GetBytes("旧内容\n"));

        var bomResult = await _write.InvokeAsync(Call("file_write", ("path", "bom.txt"), ("content", "new\n")));
        var gbkResult = await _write.InvokeAsync(Call("file_write", ("path", "gbk.txt"), ("content", "新内容\n")));

        Assert.True(bomResult.Succeeded, bomResult.Error);
        Assert.True(gbkResult.Succeeded, gbkResult.Error);
        Assert.Equal(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("new\n")), File.ReadAllBytes(bom));
        Assert.Equal(Gbk.GetBytes("新内容\n"), File.ReadAllBytes(gbk));
        Assert.Contains("gb18030", gbkResult.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_insert_only_hunk_goes_below_its_anchor()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "class A\n{\n}\nclass B\n{\n}\n");

        var result = await Patch("*** Update File: a.txt\n@@ class A\n+// after A");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("class A\n// after A\n{\n}\nclass B\n{\n}\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_stacked_anchors_narrow_the_search()
    {
        var file = Workspace("a.py");
        File.WriteAllText(file, "class A:\n    def f(self):\n        return 1\nclass B:\n    def f(self):\n        return 1\n");

        var result = await Patch("*** Update File: a.py\n@@ class B:\n@@     def f(self):\n-        return 1\n+        return 2");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(
            "class A:\n    def f(self):\n        return 1\nclass B:\n    def f(self):\n        return 2\n",
            File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_repeated_update_sections_are_applied_in_sequence()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "one\ntwo\nthree\n");

        var result = await Patch("*** Update File: a.txt\n@@\n-one\n+ONE\n*** Update File: a.txt\n@@\n-three\n+THREE");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("ONE\ntwo\nTHREE\n", File.ReadAllText(file));
        Assert.Equal("Patched 1 file(s)", result.Summary);
    }

    [Fact]
    public async Task Patch_rejects_path_added_and_updated_in_one_patch()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "one\n");

        var result = await Patch("*** Update File: a.txt\n@@\n-one\n+ONE\n*** Delete File: a.txt");

        Assert.False(result.Succeeded);
        Assert.Contains("more than one file section", result.Error, StringComparison.Ordinal);
        Assert.Equal("one\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_mismatched_removal_is_not_reported_as_already_applied()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "one\ntwo\nthree\n");

        var result = await Patch("*** Update File: a.txt\n@@\n one\n-TWO_TYPO");

        Assert.False(result.Succeeded);
        Assert.Contains("TWO_TYPO", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_bracketed_removal_applied_twice_is_already_applied()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "one\ntwo\nthree\n");
        const string patch = "*** Update File: a.txt\n@@\n one\n-two\n three";

        var first = await Patch(patch);
        var second = await Patch(patch);

        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal("Already applied", second.Summary);
        Assert.Equal("one\nthree\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_mixed_line_endings_only_touch_changed_lines()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "a\r\nb\nc\nd\n");

        var result = await Patch("*** Update File: a.txt\n@@\n-d\n+D");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("a\r\nb\nc\nD\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_crlf_file_stays_crlf()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "a\r\nb\r\n");

        var result = await Patch("*** Update File: a.txt\n@@\n a\n-b\n+B\n+C");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("a\r\nB\r\nC\r\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Patch_gbk_file_keeps_encoding()
    {
        var file = Workspace("gbk.txt");
        File.WriteAllBytes(file, Gbk.GetBytes("标题\n旧\n"));

        var result = await Patch("*** Update File: gbk.txt\n@@\n 标题\n-旧\n+新");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Gbk.GetBytes("标题\n新\n"), File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Patch_overlapping_unified_hunks_fail_without_writing()
    {
        var file = Workspace("a.txt");
        File.WriteAllText(file, "a\nb\nc\n");

        var result = await _patch.InvokeAsync(Call("apply_patch", ("patch",
            "--- a/a.txt\n+++ b/a.txt\n@@ -1,2 +1,2 @@\n a\n-b\n+B\n@@ -2,1 +2,1 @@\n-b\n+X\n")));

        Assert.False(result.Succeeded);
        Assert.Contains("overlapping", result.Error, StringComparison.Ordinal);
        Assert.Equal("a\nb\nc\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Read_gbk_file_as_text()
    {
        var file = Workspace("gbk.txt");
        File.WriteAllBytes(file, Gbk.GetBytes("标题=你好\n"));

        var read = await FileReadLineReader.ReadAsync(
            file,
            new FileReadLineReader.Selection(1, 10),
            new FileReadSettings(),
            CancellationToken.None);

        Assert.StartsWith("标题=你好", read.Body, StringComparison.Ordinal);
    }

    private string Workspace(string relative) => Path.Combine(_workspace, relative);

    private Task<ToolResult> Edit(string path, string oldText, string newText) =>
        _edit.InvokeAsync(Call("file_edit", ("path", path), ("old_text", oldText), ("new_text", newText)));

    private Task<ToolResult> Patch(string body) =>
        _patch.InvokeAsync(Call("apply_patch", ("patch", "*** Begin Patch\n" + body + "\n*** End Patch")));

    private static ToolInvocation Call(string tool, params (string Key, string Value)[] args) =>
        new(tool, args.ToDictionary(arg => arg.Key, arg => arg.Value));

    private static bool TryCreateSymlink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows without Developer Mode cannot create symlinks.
            return false;
        }
    }

    private sealed class NoOpLogger : IAppLogger
    {
        public void Debug(string messageTemplate, params object[] values) { }
        public void Information(string messageTemplate, params object[] values) { }
        public void Warning(string messageTemplate, params object[] values) { }
        public void Error(Exception exception, string messageTemplate, params object[] values) { }
        public IAppLogger ForContext(string sourceContext) => this;
    }

    private sealed class TestPathProvider(string root) : IAppPathProvider
    {
        public string RootPath { get; } = root;
        public string ConfigPath => Path.Combine(RootPath, "config");
        public string SessionsPath => Path.Combine(RootPath, "sessions");
        public string AuditPath => Path.Combine(RootPath, "audit");
        public string LogsPath => Path.Combine(RootPath, "logs");
        public string CredentialsPath => Path.Combine(RootPath, "credentials");
        public string SkillsPath => Path.Combine(RootPath, "skills");
        public void EnsureCreated() => Directory.CreateDirectory(AuditPath);
        public string ResolveSkillPath(string path) => path;
    }
}
