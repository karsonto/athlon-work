using Athlon.Agent.Core.Harness;
using Athlon.Agent.Core.Tools;

namespace Athlon.Agent.Core.Prompt;

public static class PromptModeHelper
{
    public static bool IsChatOnly(EnvironmentPromptContext context) =>
        !context.HasWorkspace;

    /// <summary>
    /// True when this turn's tool schemas are non-empty (informational only).
    /// </summary>
    public static bool HasAdvertisedTools(EnvironmentPromptContext context) =>
        context.Tools.Count > 0;

    /// <summary>
    /// Chat-only session, or a turn that explicitly suppressed tools (e.g. room LightReply).
    /// Never treat a transient empty <see cref="EnvironmentPromptContext.Tools"/> list as suppression —
    /// that incorrectly forbids function calling while schemas may still be sent / appear later.
    /// </summary>
    public static bool IsToolUseDisabled(EnvironmentPromptContext context) =>
        IsChatOnly(context) || context.SuppressToolUse;

    public static bool IsAgentMode(EnvironmentPromptContext context) =>
        context.AgentMode == SessionAgentMode.Agent;

    public static bool IsCodingMode(EnvironmentPromptContext context) =>
        context.AgentMode == SessionAgentMode.Coding;

    public static bool IsAskMode(EnvironmentPromptContext context) =>
        context.AgentMode == SessionAgentMode.Ask;

    public static bool IsPlanMode(EnvironmentPromptContext context) =>
        context.AgentMode == SessionAgentMode.Plan;

    public static bool IsDebugMode(EnvironmentPromptContext context) =>
        context.AgentMode == SessionAgentMode.Debug;

    public static bool HasTool(EnvironmentPromptContext context, string name) =>
        context.Tools.Any(tool => string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase));

    public static bool HasAny(EnvironmentPromptContext context, params string[] names) =>
        names.Any(name => HasTool(context, name));

    public static bool HasAny(EnvironmentPromptContext context, IReadOnlyList<string> names) =>
        names.Any(name => HasTool(context, name));

    public static bool HasKnowledgeTool(EnvironmentPromptContext context) =>
        HasTool(context, ToolNames.KnowledgeSearch);

    public static bool HasFileTools(EnvironmentPromptContext context) =>
        HasAny(context, ToolSurfaceGroups.WorkspaceFileTools);

    public static bool HasMcpGateway(EnvironmentPromptContext context) =>
        HasAny(context, ToolSurfaceGroups.McpGatewayTools);

    public static bool HasBrowserTools(EnvironmentPromptContext context) =>
        HasAny(context, ToolSurfaceGroups.BrowserTools);

    public static bool HasTerminalTools(EnvironmentPromptContext context) =>
        HasAny(context, ToolSurfaceGroups.TerminalTools);
}
