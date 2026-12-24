using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Browser;
using Athlon.Agent.Infrastructure.Storage;

namespace Athlon.Agent.Tests;

public sealed class BrowserRecordingTests
{
    [Fact]
    public void Redactor_MasksSensitiveHeadersAndJsonFields()
    {
        var headers = BrowserRecordingRedactor.RedactHeaders(new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer secret",
            ["Content-Type"] = "application/json"
        });
        Assert.Equal("***", headers["Authorization"]);
        Assert.Equal("application/json", headers["Content-Type"]);

        var body = BrowserRecordingRedactor.RedactBody("""{"user":"a","password":"p","nested":{"token":"t"}}""");
        Assert.Contains("\"password\":\"***\"", body, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"***\"", body, StringComparison.Ordinal);
        Assert.Contains("\"user\":\"a\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void FileStore_RoundTripsStepsAndNetwork()
    {
        var root = Path.Combine(Path.GetTempPath(), "athlon-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new BrowserRecordingFileStore(
                new SessionDirectoryService(new TestPaths(root), new AgentRunContextAccessor()));
            const string sessionId = "s1";
            const string recordingId = "rec-1";
            store.Start(sessionId, recordingId, "https://example.com/login");
            store.AppendStep(sessionId, recordingId, new BrowserRecordingStep(
                1, 10, "action", "click", "https://example.com/login", "Login",
                "button", "Sign in", "Sign in", "#login", null, null, null, null, null));
            store.WriteNetworkDetail(sessionId, recordingId, new BrowserNetworkEntryDetail(
                new BrowserNetworkEntrySummary(
                    "req-1", "POST", "https://example.com/api/login", 200, "Fetch", "application/json",
                    11, true, true, 12, null),
                new Dictionary<string, string> { ["Authorization"] = "Bearer secret" },
                """{"user":"a","password":"p"}""",
                new Dictionary<string, string> { ["content-type"] = "application/json" },
                """{"ok":true,"token":"abc"}""",
                false,
                null));
            store.AppendStep(sessionId, recordingId, new BrowserRecordingStep(
                2, 11, "network", "POST", "https://example.com/api/login", null,
                null, null, null, null, null, "req-1", "POST", 200, "Fetch"));
            store.Stop(sessionId, recordingId);

            var listed = store.List(sessionId);
            Assert.Single(listed);
            Assert.Equal(recordingId, listed[0].RecordingId);
            Assert.False(listed[0].Active);
            Assert.Equal(2, listed[0].StepCount);
            Assert.Equal(1, listed[0].NetworkCount);

            var read = store.Read(sessionId, recordingId, 0, 10);
            Assert.Equal(2, read.TotalSteps);
            Assert.Equal("click", read.Steps[0].Action);

            var network = store.GetNetwork(sessionId, recordingId, "req-1");
            Assert.Equal("***", network.Detail.RequestHeaders["Authorization"]);
            Assert.Contains("\"password\":\"***\"", network.Detail.RequestBody, StringComparison.Ordinal);
            Assert.Contains("\"token\":\"***\"", network.Detail.ResponseBody, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
                // Temp cleanup is best-effort.
            }
        }
    }

    [Fact]
    public async Task RecordingTool_MissingIds_FailBeforeHost()
    {
        var tool = new BrowserRecordingTool(NullBrowserAutomationHost.Instance);
        var read = await tool.InvokeAsync(new ToolInvocation(
            "browser_recording",
            ToolCallArguments.FromStrings(new Dictionary<string, string> { ["action"] = "read" })));
        Assert.False(read.Succeeded);
        Assert.Contains("recordingId", read.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var network = await tool.InvokeAsync(new ToolInvocation(
            "browser_recording",
            ToolCallArguments.FromStrings(new Dictionary<string, string>
            {
                ["action"] = "network_get",
                ["recordingId"] = "rec-1"
            })));
        Assert.False(network.Succeeded);
    }

    private sealed class TestPaths(string root) : IAppPathProvider
    {
        public string RootPath => root;
        public string ConfigPath => root;
        public string SessionsPath => root;
        public string AuditPath => root;
        public string LogsPath => root;
        public string CredentialsPath => root;
        public string SkillsPath => root;
        public void EnsureCreated() => Directory.CreateDirectory(root);
        public string ResolveSkillPath(string path) => path;
    }
}
