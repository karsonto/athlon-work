using Athlon.Agent.Core;
using Athlon.Agent.Core.Browser;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Browser;
using Athlon.Agent.Infrastructure.Storage;

namespace Athlon.Agent.Tests;

public sealed class BrowserRecordingTests
{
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
            store.AppendStep(sessionId, recordingId, new BrowserRecordingStep(
                2, 10, "action", "type", "https://example.com/login", "Login",
                "input", "password", "", "input[name=\"password\"]", "hunter2", null, null, null, null));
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
                3, 11, "network", "POST", "https://example.com/api/login", null,
                null, null, null, null, null, "req-1", "POST", 200, "Fetch"));
            store.Stop(sessionId, recordingId);

            var listed = store.List(sessionId);
            Assert.Single(listed);
            Assert.Equal(recordingId, listed[0].RecordingId);
            Assert.False(listed[0].Active);
            Assert.Equal(3, listed[0].StepCount);
            Assert.Equal(1, listed[0].NetworkCount);

            var read = store.Read(sessionId, recordingId, 0, 10);
            Assert.Equal(3, read.TotalSteps);
            Assert.Equal("click", read.Steps[0].Action);
            Assert.Equal("hunter2", read.Steps[1].Value);

            store.AppendStep(sessionId, recordingId, new BrowserRecordingStep(
                4, 12, "action", "click", "https://pay.example.com/checkout", "Pay",
                "button", "Confirm", "Confirm", "#confirm", null, null, null, null, null,
                "https://pay.example.com/checkout"));
            var iframeRead = store.Read(sessionId, recordingId, 3, 1);
            Assert.Equal("https://pay.example.com/checkout", iframeRead.Steps[0].FrameUrl);

            var network = store.GetNetwork(sessionId, recordingId, "req-1");
            Assert.Equal("Bearer secret", network.Detail.RequestHeaders["Authorization"]);
            Assert.Contains("\"password\":\"p\"", network.Detail.RequestBody, StringComparison.Ordinal);
            Assert.Contains("\"token\":\"abc\"", network.Detail.ResponseBody, StringComparison.Ordinal);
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
    public void CdpHelpers_KeyIframeRequestsAndSkipParentOopifEvents()
    {
        Assert.Equal("req-1", Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.NetworkKey("", "req-1"));
        Assert.Equal("SESSION:req-1", Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.NetworkKey("SESSION", "req-1"));

        var oopif = new HashSet<string>(StringComparer.Ordinal) { "FRAME1" };
        Assert.True(Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.ShouldSkipParentFrameEvent("", "FRAME1", oopif));
        Assert.False(Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.ShouldSkipParentFrameEvent("SESSION", "FRAME1", oopif));
        Assert.False(Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.ShouldSkipParentFrameEvent("", "MAIN", oopif));

        Assert.True(Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.TryReadAttachedTarget(
            """
            {
              "sessionId": "S1",
              "waitingForDebugger": false,
              "targetInfo": { "targetId": "FRAME1", "type": "iframe", "url": "https://pay.example.com/" }
            }
            """,
            out var sessionId,
            out var targetId,
            out var targetType,
            out var targetUrl,
            out var waiting));
        Assert.Equal("S1", sessionId);
        Assert.Equal("FRAME1", targetId);
        Assert.Equal("iframe", targetType);
        Assert.Equal("https://pay.example.com/", targetUrl);
        Assert.False(waiting);
        Assert.True(Athlon.Agent.App.Services.Browser.BrowserRecordingCdp.IsChildTarget(targetType));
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
