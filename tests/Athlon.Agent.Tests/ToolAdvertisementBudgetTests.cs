using Athlon.Agent.Core;
using Athlon.Agent.Core.Tools;

namespace Athlon.Agent.Tests;

public sealed class ToolAdvertisementBudgetTests
{
    [Fact]
    public void Cap_DoesNotChangeWhenUnderLimit()
    {
        var tools = Enumerable.Range(0, 10)
            .Select(i => new ToolDefinition($"t{i}", "d", ToolSchema.Object().Build()))
            .ToArray();
        var capped = ToolAdvertisementBudget.Cap(tools, max: 20);
        Assert.Equal(10, capped.Count);
    }

    [Fact]
    public void Cap_KeepsHighestPriorityTools()
    {
        var tools = new[]
        {
            new ToolDefinition("profile_get", "d", ToolSchema.Object().Build()),
            new ToolDefinition("file_read", "d", ToolSchema.Object().Build()),
            new ToolDefinition("execute_command", "d", ToolSchema.Object().Build()),
            new ToolDefinition("diagnose_logs", "d", ToolSchema.Object().Build()),
        };
        var capped = ToolAdvertisementBudget.Cap(tools, max: 2);
        Assert.Equal(2, capped.Count);
        Assert.Contains(capped, t => t.Name == "file_read");
        Assert.Contains(capped, t => t.Name == "execute_command");
    }

    [Fact]
    public void RequiresApproval_ExemptsExecuteCommandAwaitKill()
    {
        var definition = new ToolDefinition(
            "execute_command",
            "d",
            ToolSchema.Object().Build(),
            RequiresApproval: true,
            InvocationPolicy: ToolInvocationPolicy.Ask);

        Assert.True(ToolInvocationPolicyEnforcer.RequiresApproval(
            definition,
            ToolCallArguments.Parse("""{"action":"run","command":"echo hi"}""")));
        Assert.False(ToolInvocationPolicyEnforcer.RequiresApproval(
            definition,
            ToolCallArguments.Parse("""{"action":"await","command_id":"x"}""")));
        Assert.False(ToolInvocationPolicyEnforcer.RequiresApproval(
            definition,
            ToolCallArguments.Parse("""{"action":"kill","command_id":"x"}""")));
    }

}
