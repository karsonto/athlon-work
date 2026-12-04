using Athlon.Agent.Core.Harness;



namespace Athlon.Agent.Core.Prompt;



public static class PromptModeHelper

{

    public static bool IsChatOnly(EnvironmentPromptContext context) =>

        !context.HasWorkspace;



    /// <summary>
    /// True when the model was not given any tool schemas for this turn.
    /// Workspace may still be set (e.g. room LightReply); do not ask for function calling.
    /// </summary>
    public static bool HasAdvertisedTools(EnvironmentPromptContext context) =>

        context.Tools.Count > 0;



    /// <summary>
    /// Chat-only session, or a turn that intentionally advertised zero tools.
    /// </summary>
    public static bool IsToolUseDisabled(EnvironmentPromptContext context) =>

        IsChatOnly(context) || !HasAdvertisedTools(context);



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



    public static bool HasKnowledgeTool(EnvironmentPromptContext context) =>

        HasTool(context, "knowledge_search");



    public static bool HasFileTools(EnvironmentPromptContext context) =>

        HasAny(context, "file_read", "file_write", "file_edit", "file_list");



    public static bool HasMcpGateway(EnvironmentPromptContext context) =>

        HasAny(context, "mcp_search", "mcp_call", "mcp_describe");

}

