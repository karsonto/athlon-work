namespace Athlon.Agent.Core.Prompt;



using Athlon.Agent.Core.Harness;



public sealed class EnvironmentPromptContext

{

    public required AgentSession Session { get; init; }



    public string? WorkspaceRoot { get; init; }



    public string? WorkspaceName { get; init; }



    public WorkspaceKind WorkspaceKind { get; init; } = WorkspaceKind.Local;



    public IReadOnlyList<string> IgnorePatterns { get; init; } = [];



    public required IReadOnlyList<ToolDefinition> Tools { get; init; }



    public required string SkillsDirectory { get; init; }



    public required IAgentHostEnvironment Host { get; init; }



    public required PromptSettings PromptSettings { get; init; }



    public string? SsoUserDisplayName { get; init; }



    public SessionAgentMode AgentMode { get; init; } = SessionAgentMode.Agent;



    /// <summary>Variables available for <c>{{name}}</c> interpolation after section assembly.</summary>

    public IReadOnlyDictionary<string, string?> Variables { get; init; } =

        new Dictionary<string, string?>(StringComparer.Ordinal);



    public bool HasWorkspace => !string.IsNullOrWhiteSpace(WorkspaceRoot);

    /// <summary>
    /// When true, this turn intentionally withholds native tool use (e.g. room LightReply).
    /// Do not infer this from an empty <see cref="Tools"/> snapshot — that is not reliable.
    /// </summary>
    public bool SuppressToolUse { get; init; }

}

