using Athlon.Agent.Infrastructure.Room;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.Tests;

public sealed class CloudContainerPathTests
{
    private sealed class TestPathProvider(string rootPath) : IAppPathProvider
    {
        public string RootPath { get; } = rootPath;
        public string ConfigPath => Path.Combine(rootPath, "config");
        public string SessionsPath => Path.Combine(rootPath, "sessions");
        public string AuditPath => Path.Combine(rootPath, "audit");
        public string LogsPath => Path.Combine(rootPath, "logs");
        public string CredentialsPath => Path.Combine(rootPath, "credentials");
        public string SkillsPath => Path.Combine(rootPath, "skills");
        public void EnsureCreated() { }
        public string ResolveSkillPath(string path) =>
            Path.IsPathRooted(path) ? path : Path.Combine(SkillsPath, path);
    }

    [Fact]
    public void WorkspaceKind_Container_UsesUnixPaths()
    {
        Assert.True(WorkspaceKinds.UsesUnixPaths(WorkspaceKind.Container));
        Assert.Equal("container", WorkspaceKinds.ToSettingsValue(WorkspaceKind.Container));
        Assert.Equal(WorkspaceKind.Container, WorkspaceKinds.Parse("container"));
    }

    [Fact]
    public void WorkspaceGuard_Container_NormalizesUnderWorkspaceWithoutWindowsFullPath()
    {
        var context = new ActiveWorkspaceContext();
        context.SetWorkspace("/workspace", WorkspaceKind.Container, "cloud", "cloud");
        var guard = new WorkspaceGuard(
            context,
            new AgentRunContextAccessor(),
            new AppSettings(),
            new TestPathProvider(Path.Combine(Path.GetTempPath(), ".athlon-agent")));

        Assert.Equal(WorkspaceKind.Container, guard.CurrentKind);
        Assert.Equal("/workspace/src/a.cs", guard.Normalize("src/a.cs"));
        Assert.Equal("/workspace/readme.md", guard.Normalize("/workspace/readme.md"));
        Assert.True(guard.IsInsideWorkspace("/workspace/src/a.cs"));
        Assert.False(guard.IsInsideWorkspace("/tmp/x"));
        Assert.True(guard.IsAllowedExecuteCommandWorkingDirectory("/skills/demo"));
        Assert.False(guard.IsAllowedExecuteCommandWorkingDirectory("/etc"));
    }

    [Fact]
    public void AgentRunContext_CreateRoot_Container_KeepsUnixRoot()
    {
        var session = AgentSession.Create("room") with { ActiveWorkspace = "/workspace" };
        var ctx = AgentRunContext.CreateRoot(
            session,
            "run-1",
            toolRouter: null!,
            promptOrchestrator: null!,
            ignorePatterns: [],
            workspaceKind: WorkspaceKind.Container);

        Assert.Equal("/workspace", ctx.WorkspaceRoot);
        Assert.Equal(WorkspaceKind.Container, ctx.WorkspaceKind);
    }

    [Fact]
    public void AttachmentMirrorDir_Container_IsUnderWorkspace()
    {
        var dir = RoomWorkspaceBinding.AttachmentMirrorDir("/workspace", "room1", WorkspaceKind.Container);
        Assert.Equal("/workspace/user-upload", dir);
    }

    [Fact]
    public void TryResolveContainerPath_UseContainerPaths_AcceptsWorkspacePath()
    {
        var context = new ActiveWorkspaceContext();
        context.SetWorkspace("/workspace", WorkspaceKind.Container, "cloud", "cloud");
        var guard = new WorkspaceGuard(
            context,
            new AgentRunContextAccessor(),
            new AppSettings(),
            new TestPathProvider(Path.Combine(Path.GetTempPath(), ".athlon-agent")));

        using var scope = RoomAgentTurnScope.Enter(
            new RoomAgentTurnOptions(
                "room-1",
                RoomAgentRuntimeModes.CloudSandbox,
                PathMap: null,
                HostWorkspaceRoot: @"D:\test",
                UseContainerPaths: true));

        var ok = RoomDockerToolFactory.TryResolveContainerPath(
            new ToolInvocation("file_read", new Dictionary<string, string>
            {
                ["path"] = "/workspace/a.txt"
            }),
            guard,
            out var hostPath,
            out var containerPath,
            out var error);

        Assert.True(ok, error.Error);
        Assert.Equal("/workspace/a.txt", hostPath);
        Assert.Equal("/workspace/a.txt", containerPath);
        Assert.Equal("/workspace/a.txt", RoomDockerToolFactory.HostDisplay(hostPath));
    }

    [Fact]
    public void TryResolveContainerPath_UseContainerPaths_RejectsHostDrivePath()
    {
        var context = new ActiveWorkspaceContext();
        context.SetWorkspace("/workspace", WorkspaceKind.Container, "cloud", "cloud");
        var guard = new WorkspaceGuard(
            context,
            new AgentRunContextAccessor(),
            new AppSettings(),
            new TestPathProvider(Path.Combine(Path.GetTempPath(), ".athlon-agent")));

        using var scope = RoomAgentTurnScope.Enter(
            new RoomAgentTurnOptions(
                "room-1",
                RoomAgentRuntimeModes.CloudSandbox,
                UseContainerPaths: true));

        // Absolute Windows path is outside /workspace after Unix normalize (treated as relative → under /workspace/... weird)
        // Drive-letter absolute won't be under /workspace.
        var drivePath = OperatingSystem.IsWindows() ? @"D:\test\a.txt" : "/mnt/d/test/a.txt";
        var ok = RoomDockerToolFactory.TryResolveContainerPath(
            new ToolInvocation("file_read", new Dictionary<string, string>
            {
                ["path"] = drivePath
            }),
            guard,
            out _,
            out _,
            out var error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
    }
}
