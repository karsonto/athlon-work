using System.Text;
using Athlon.Agent.Core;
using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Prompt;

namespace Athlon.Agent.Tests;

public sealed class ToolsPolicySectionTests
{
    private static readonly ToolDefinition[] FullWorkspaceTools =
    [
        new("read", "r", ToolSchema.Object().Build()),
        new("file_write", "w", ToolSchema.Object().Build()),
        new("file_edit", "e", ToolSchema.Object().Build()),
        new("apply_patch", "p", ToolSchema.Object().Build()),
        new("execute_command", "x", ToolSchema.Object().Build()),
        new("todo_write", "t", ToolSchema.Object().Build()),
        new("mcp_search", "ms", ToolSchema.Object().Build()),
        new("mcp_call", "mc", ToolSchema.Object().Build()),
    ];

    [Fact]
    public void Append_WorkspaceMode_IncludesGeneralToolRules()
    {
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(builder, CreateContext(hasWorkspace: true, tools: FullWorkspaceTools));

        var text = builder.ToString();
        Assert.Contains("Tools:", text, StringComparison.Ordinal);
        Assert.Contains("follow its schema", text, StringComparison.Ordinal);
        Assert.Contains("block_until_ms", text, StringComparison.Ordinal);
        Assert.Contains("Native tools via function calling", text, StringComparison.Ordinal);
        Assert.Contains("PowerShell is disabled by group policy", text, StringComparison.Ordinal);
        Assert.Contains("findstr", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_WorkspaceMode_DoesNotDuplicateFileToolGuidance()
    {
        var fileBuilder = new StringBuilder();
        new FileToolsPolicySection().Append(fileBuilder, CreateContext(hasWorkspace: true, tools: FullWorkspaceTools));
        var toolsBuilder = new StringBuilder();
        new ToolsPolicySection().Append(toolsBuilder, CreateContext(hasWorkspace: true, tools: FullWorkspaceTools));

        var fileText = fileBuilder.ToString();
        var toolsText = toolsBuilder.ToString();
        Assert.Contains("character-for-character", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain("character-for-character", toolsText, StringComparison.Ordinal);
        Assert.DoesNotContain("Prefer search before read", toolsText, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_WithMcpTools_DoesNotListIndividualMcpTools()
    {
        var tools = new[]
        {
            new ToolDefinition("read", "Read a file", ToolSchema.Object().Build()),
            new ToolDefinition("mcp_server__echo", "Echo via MCP", ToolSchema.Object().Build(), Source: "mcp"),
            new ToolDefinition("mcp_server__search", "Search via MCP", ToolSchema.Object().Build(), Source: "mcp")
        };
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(builder, CreateContext(hasWorkspace: true, tools));

        var text = builder.ToString();
        Assert.Contains("advertised only via function schemas", text, StringComparison.Ordinal);
        Assert.DoesNotContain("- mcp_server__echo:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("- mcp_server__search:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_AskMode_UsesReadOnlyPolicyWithoutShellGuidance()
    {
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(
            builder,
            CreateContext(hasWorkspace: true, tools: FullWorkspaceTools, mode: SessionAgentMode.Ask));

        var text = builder.ToString();
        Assert.Contains("read-only", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reject mutation", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cmd.exe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_PlanMode_RejectsMutationEvenIfRememberedFromAgentTurns()
    {
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(
            builder,
            CreateContext(hasWorkspace: true, tools: FullWorkspaceTools, mode: SessionAgentMode.Plan));

        var text = builder.ToString();
        Assert.Contains("publish_plan", text, StringComparison.Ordinal);
        Assert.Contains("earlier Agent turns", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Native tools via function calling", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_TodoTool_RequiresTodoMaintenanceForWrites()
    {
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(
            builder,
            CreateContext(hasWorkspace: true, tools: FullWorkspaceTools, mode: SessionAgentMode.Agent));

        var text = builder.ToString();
        Assert.Contains("todo_write", text, StringComparison.Ordinal);
        Assert.Contains("Long-task discipline", text, StringComparison.Ordinal);
        Assert.Contains("Shell:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_AgentMode_TodoLineStaysWhenToolIsAbsent()
    {
        var withoutTodo = FullWorkspaceTools.Where(tool => tool.Name != "todo_write").ToArray();
        var withBuilder = new StringBuilder();
        var withoutBuilder = new StringBuilder();
        new ToolsPolicySection().Append(
            withBuilder,
            CreateContext(hasWorkspace: true, tools: FullWorkspaceTools, mode: SessionAgentMode.Agent));
        new ToolsPolicySection().Append(
            withoutBuilder,
            CreateContext(hasWorkspace: true, tools: withoutTodo, mode: SessionAgentMode.Agent));

        Assert.Equal(withBuilder.ToString(), withoutBuilder.ToString());
        Assert.Contains("maintain an accurate todo list", withoutBuilder.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Append_WorkspaceWithEmptyTools_StillAllowsAdvertisedFunctionCalling()
    {
        // Empty Tools must NOT be treated as an intentional suppress — that broke normal turns.
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(
            builder,
            CreateContext(hasWorkspace: true, tools: Array.Empty<ToolDefinition>(), mode: SessionAgentMode.Agent));

        var text = builder.ToString();
        Assert.Contains("Native tools via function calling", text, StringComparison.Ordinal);
        Assert.DoesNotContain("No tools are available", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_SuppressToolUse_ForbidsFunctionCallingEvenWithWorkspace()
    {
        var builder = new StringBuilder();
        new ToolsPolicySection().Append(
            builder,
            CreateContext(
                hasWorkspace: true,
                tools: FullWorkspaceTools,
                mode: SessionAgentMode.Agent,
                suppressToolUse: true));

        var text = builder.ToString();
        Assert.Contains("No tools are available", text, StringComparison.Ordinal);
        Assert.Contains("do not attempt function calling", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Native tools via function calling", text, StringComparison.Ordinal);
    }

    private static EnvironmentPromptContext CreateContext(
        bool hasWorkspace,
        IReadOnlyList<ToolDefinition> tools,
        SessionAgentMode mode = SessionAgentMode.Agent,
        bool suppressToolUse = false) =>
        new()
        {
            Session = AgentSession.Create("tools-policy-test"),
            WorkspaceRoot = hasWorkspace ? @"C:\work\demo" : null,
            Tools = tools,
            SkillsDirectory = @"C:\Users\test\.athlon-agent\skills",
            Host = new PromptTestHelpers.FakeHostEnvironment(@"C:\Users\test\.athlon-agent\skills", @"C:\Users\test\.athlon-agent"),
            PromptSettings = new PromptSettings(),
            AgentMode = mode,
            SuppressToolUse = suppressToolUse,
        };
}
