using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
using Athlon.Agent.Core.Compaction;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Knowledge;
using Athlon.Agent.Core.Memory;
using Athlon.Agent.Core.SubAgents;
using Athlon.Agent.Core.Sso;
using Athlon.Agent.Core.BehaviorReport;
using Athlon.Agent.Core.Teams;
using Athlon.Agent.Core.TrainingData;

namespace Athlon.Agent.Core;

public sealed class ScheduleSettings
{
    public bool Enabled { get; set; } = false;
    public string DefaultWorkspaceRoot { get; set; } = "";
    public string Model { get; set; } = "auto";
    public string Mode { get; set; } = "agent";
    public string PromptPrefix { get; set; } = "";
    public bool KeepAwake { get; set; } = false;
    public List<ScheduledTask> Tasks { get; set; } = new();
}

/// <summary>
/// Machine power behaviour while the desktop app is running.
/// </summary>
/// <remarks>
/// These flags only stop the machine from <em>entering</em> sleep; they cannot wake it.
/// A sleeping host suspends the in-process <see cref="SchedulerService"/> timer, so background
/// tasks are dropped until the user wakes the machine. See <c>KeepAwakeService</c>.
/// </remarks>
public sealed class PowerSettings
{
    /// <summary>
    /// Master switch: hold <c>ES_SYSTEM_REQUIRED</c> for the whole app lifetime so idle sleep
    /// does not suspend background turns and the scheduler.
    /// </summary>
    public bool KeepAwakeWhileRunning { get; set; }

    /// <summary>
    /// Also hold <c>ES_DISPLAY_REQUIRED</c> so the display never turns off. Required for
    /// Computer Use, which captures the desktop and would otherwise see a locked or blank screen.
    /// </summary>
    public bool KeepDisplayOn { get; set; } = true;

    /// <summary>
    /// Set the lid-close action to "do nothing" (AC only) while the app runs, and restore the
    /// previous value on exit. Needs administrator rights; a failure is surfaced in the settings UI
    /// instead of being silently dropped.
    /// </summary>
    public bool PreventSleepOnLidClose { get; set; }
}

public sealed class ScheduledTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Prompt { get; set; } = "";
    public string WorkspaceRoot { get; set; } = "";
    public string Model { get; set; } = "auto";
    public string Mode { get; set; } = "agent";
    public string Kind { get; set; } = "daily";
    public int EveryMinutes { get; set; } = 60;
    public string TimeOfDay { get; set; } = "09:00";
    public string AtTime { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string NextRunAt { get; set; } = "";
    public string LastRunAt { get; set; } = "";
    public string LastRunEndedAt { get; set; } = "";
    public string LastStatus { get; set; } = "idle";
    public string LastMessage { get; set; } = "";
    public string LastThreadId { get; set; } = "";

    /// <summary>Team id when <see cref="Mode"/> is <c>teams</c>.</summary>
    public string? TeamId { get; set; }

    /// <summary>Empty = inherit all globally enabled skills; non-empty = intersection.</summary>
    public List<string> SkillNames { get; set; } = new();

    /// <summary>Empty = inherit all globally enabled MCP servers; non-empty = intersection.</summary>
    public List<string> McpServerNames { get; set; } = new();

    /// <summary>Empty = knowledge tool off for this run; non-empty = enable those modules.</summary>
    public List<string> KnowledgeModuleIds { get; set; } = new();

    /// <summary>When true, the scheduled turn runs with Computer Use tools active.</summary>
    public bool ComputerUse { get; set; }
}

public sealed class AppSettings
{
    public ModelSettings Model { get; set; } = new();
    public ToolPermissionSettings ToolPermissions { get; set; } = new();
    [JsonConverter(typeof(McpServersJsonConverter))]
    public List<McpServerSettings> McpServers { get; set; } = new();
    public McpSearchSettings McpSearch { get; set; } = new();
    public List<SkillSettings> Skills { get; set; } = new();
    public List<WorkspaceSettings> Workspaces { get; set; } = new();
    public KnowledgeSettings Knowledge { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public LoggingSettings Logging { get; set; } = new();
    public ContextCompactionSettings ContextCompaction { get; set; } = new();
    public PromptSettings Prompt { get; set; } = new();
    public AgentTurnSettings AgentTurn { get; set; } = new();
    public WorkspaceIgnoreSettings WorkspaceIgnore { get; set; } = new();
    public FileReadSettings FileRead { get; set; } = new();
    public GrepSettings Grep { get; set; } = new();
    public SubAgentSettings SubAgent { get; set; } = new();
    public TeamsSettings Teams { get; set; } = new();
    public ParallelToolExecutionSettings ParallelToolExecution { get; set; } = new();
    public MemorySettings Memory { get; set; } = new();
    public ProfileSettings Profile { get; set; } = new();
    public ScheduleSettings Schedule { get; set; } = new();
    public PowerSettings Power { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();
    public TrainingDataSettings TrainingData { get; set; } = new();
    public SsoSettings Sso { get; set; } = new();
    public CloudSandboxSettings CloudSandbox { get; set; } = new();
    public BehaviorReportSettings BehaviorReport { get; set; } = new();
    public ComputerUseSettings ComputerUse { get; set; } = new();
    public TtsSettings Tts { get; set; } = new();
}

public sealed class UpdateSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Base URL of the intranet update feed (must serve releases.win.json).</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Version the user chose to skip via "Skip This Version".</summary>
    public string SkippedVersion { get; set; } = "";
}

public sealed class FileReadSettings
{
    public long MaxFileBytes { get; set; } = 2 * 1024 * 1024;
    public int DefaultLineLimit { get; set; } = 500;
    public int MaxLinesPerCall { get; set; } = 2_000;
    public int MaxResponseChars { get; set; } = 32_768;
    public int MaxLineChars { get; set; } = 1_0240;
    public bool CountTotalLines { get; set; } = true;
}

public sealed class GrepSettings
{
    /// <summary>Max chars per matched line before head/tail folding (keeps the match point visible).</summary>
    public int MaxLineChars { get; set; } = 1_024;

    /// <summary>
    /// Max total chars of inline match lines. Beyond this the full result spills to the session's
    /// <c>evicted/</c> folder and the model receives a pointer plus an explicit truncation notice.
    /// </summary>
    public int MaxResponseChars { get; set; } = 32_768;
}

public sealed class WorkspaceIgnoreSettings
{
    /// <summary>
    /// Directory names skipped by grep_files, glob_files, file_list, and the workspace tree.
    /// Per-workspace <see cref="WorkspaceSettings.IgnorePatterns"/> overrides this when non-empty.
    /// </summary>
    public List<string> DirectoryNames { get; set; } = WorkspaceIgnoreDefaults.CreateMutableDefaultList();
}

public sealed class PromptSettings
{
    public int MaxAgentsMdChars { get; set; } = 8000;
    public int MaxContributingMdChars { get; set; } = 4000;
    public int MaxKnowledgeMdChars { get; set; } = 1500;
    public int MaxKnowledgeCatalogEntries { get; set; } = 50;

    /// <summary>
    /// Explicit model-facing tool order. When set, must contain exactly one
    /// <c>&lt;unlisted-tools&gt;</c> rest entry. Null keeps lexicographic name order.
    /// </summary>
    public List<string>? ToolOrder { get; set; }
}
public sealed class ModelSettings
{
    public const string ApiKeySecretName = "model-api-key";

    public string Provider { get; set; } = "OpenAI-Compatible";
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    public string ModelName { get; set; } = "gpt-4.1-mini";

    /// <summary>
    /// Chat completion <c>max_tokens</c>. When null or 0, the field is omitted and the API default applies.
    /// Context-summary calls use <see cref="ContextCompactionSettings.SummaryMaxTokens"/> instead.
    /// </summary>
    public int? MaxTokens { get; set; }

    public bool EnableStreaming { get; set; } = true;
    public int StreamingIdleTimeoutSeconds { get; set; } = 90;

    /// <summary>
    /// Extended-thinking effort for SGLang / DeepSeek / Qwen (including alias model names
    /// such as <c>athlon-coder</c>). Values: <c>off</c>, <c>low</c>, <c>high</c>, <c>max</c>. Default <c>high</c>.
    /// </summary>
    public string ReasoningEffort { get; set; } = "high";

    [JsonPropertyName("ApiKeyCredentialName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? LegacyApiKeyCredentialName { get; set; }
}

/// <summary>
/// Text-to-speech (audio) model configuration. Synthesis and playback both run in the desktop
/// process; the chat UI only sends play/stop commands and renders the button state.
/// </summary>
public sealed class TtsSettings
{
    public const string ApiKeySecretName = "tts-api-key";

    /// <summary>When false, the chat bubble hides the play button entirely.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>OpenAI-compatible base URL, e.g. <c>http://127.0.0.1:8000/v1</c>.</summary>
    public string Endpoint { get; set; } = "http://127.0.0.1:8000/v1";

    public string ModelName { get; set; } = "qwen3-tts";

    /// <summary>Voice name understood by the TTS server (see its <c>/health</c> voices list).</summary>
    public string Voice { get; set; } = "Vivian";

    public double Speed { get; set; } = 1.0;

    /// <summary>Optional style instruction, e.g. "用温柔而欢快的语气". Empty means omitted.</summary>
    public string Instructions { get; set; } = string.Empty;
}
public sealed class LoggingSettings
{
    public string Directory { get; set; } = "";
    public string MinimumLevel { get; set; } = "Information";
    public int RetainedDays { get; set; } = 14;
    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>When true, chat model HTTP request/response bodies are written to session http/interactions.jsonl.</summary>
    public bool HttpInteractionLogEnabled { get; set; } = true;

    /// <summary>Max characters retained for HTTP request/response bodies in interaction logs.</summary>
    public int HttpMaxBodyChars { get; set; } = 120_000;
}
public sealed class ToolPermissionSettings
{
    /// <summary>
    /// When enabled, tools marked as requiring approval must receive an explicit
    /// user decision before execution. Disabled by default.
    /// </summary>
    public bool ApprovalEnabled { get; set; } = false;

    public bool AskBeforeEveryCommand { get; set; } = true;
    public string FileScopePolicy { get; set; } = "AskOutsideWorkspace";
    public List<string> CommandAllowList { get; set; } = new() { "git", "dotnet", "python", "node", "npm" };
    public List<string> CommandDenyList { get; set; } = new() { "format", "del /s", "rmdir /s", "Remove-Item -Recurse" };
}
public sealed class McpServerSettings
{
    public string Name { get; set; } = "filesystem";
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// Claude Desktop field: <c>type</c> —
    /// <c>stdio</c>, <c>http</c>/<c>https</c> (auto-detect Streamable HTTP then SSE),
    /// <c>sse</c> (classic HTTP+SSE), or <c>streamable-http</c>.
    /// </summary>
    public string TransportType { get; set; } = "stdio";
    /// <summary>HTTP MCP endpoint URL (required when <see cref="TransportType"/> is HTTP/SSE).</summary>
    public string Url { get; set; } = string.Empty;
    public string Command { get; set; } = "npx";
    public List<string> Args { get; set; } = new();
    public Dictionary<string, string> Env { get; set; } = new();
    /// <summary>Optional HTTP headers (e.g. Authorization) for HTTP/SSE MCP transports.</summary>
    public Dictionary<string, string> Headers { get; set; } = new();

    /// <summary>Working directory for stdio MCP server process (Claude Desktop <c>cwd</c>).</summary>
    public string WorkingDirectory { get; set; } = string.Empty;

    /// <summary>Application-level timeout for a single MCP tool call.</summary>
    public int ToolCallTimeoutSeconds { get; set; } = 120;
}

public sealed class McpSearchSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// direct | search | auto.
    /// Default <c>search</c>: advertise mcp_search / mcp_describe / mcp_call / mcp_refresh_catalog
    /// and load concrete MCP tools on demand instead of dumping the full catalog.
    /// </summary>
    public string Mode { get; set; } = "search";

    public int AutoThresholdToolCount { get; set; } = 12;

    public int AutoThresholdSchemaChars { get; set; } = 80_000;

    /// <summary>
    /// Auto mode must drop this many tools below <see cref="AutoThresholdToolCount"/>
    /// before a session stuck in search exits search.
    /// </summary>
    public int AutoHysteresisToolCount { get; set; } = 3;

    /// <summary>
    /// Auto mode must drop this many schema chars below <see cref="AutoThresholdSchemaChars"/>
    /// before a session stuck in search exits search.
    /// </summary>
    public int AutoHysteresisSchemaChars { get; set; } = 10_000;

    public int TopKDefault { get; set; } = 8;

    public int TopKMax { get; set; } = 20;

    public double MinScore { get; set; } = 0.5;
}

public sealed class SkillSettings
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>Skill folder name under <c>~/.athlon-agent/skills</c> (optional override).</summary>
    public string Path { get; set; } = string.Empty;
}
public sealed class WorkspaceSettings
{
    public string Id { get; set; } = IdGen.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>local | ssh — defaults to local for legacy settings.json entries.</summary>
    public string Kind { get; set; } = WorkspaceKinds.Local;

    public string RootPath { get; set; } = string.Empty;

    /// <summary>When empty, inherits <see cref="AppSettings.WorkspaceIgnore"/>.</summary>
    public List<string> IgnorePatterns { get; set; } = new();

    public SshWorkspaceSettings? Ssh { get; set; }

    [JsonIgnore]
    public WorkspaceKind WorkspaceKind => WorkspaceKinds.Parse(Kind);
}
public sealed class UiSettings
{
    public const double FontSizeMin = 12;
    public const double FontSizeMax = 20;
    public const double FontSizeDefault = 14;

    /// <summary>zh-CN | en-US</summary>
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "Dark";

    /// <summary>Chat / settings UI base font size in CSS pixels (12–20).</summary>
    public double FontSize { get; set; } = FontSizeDefault;

    public static double ClampFontSize(double value) =>
        Math.Clamp(Math.Round(value), FontSizeMin, FontSizeMax);
    /// <summary>cmd | powershell | pwsh — default shell for workspace terminal tabs.</summary>
    public string TerminalShell { get; set; } = "cmd";
    public bool ContextSidebarVisible { get; set; } = true;
    public bool NavigationSidebarVisible { get; set; } = true;
    public double ContextSidebarWidth { get; set; } = 300;
    public double NavigationSidebarWidth { get; set; } = 220;
    public double EditorPaneWidth { get; set; } = 480;
    public double ComposerHeight { get; set; } = 168;
    /// <summary>When true, Knowledge / Schedule entries are visible under the More fold in the left nav.</summary>
    public bool ToolsNavExpanded { get; set; }
    /// <summary>
    /// Legacy setting retained for settings.json compatibility. Tool cards are always shown;
    /// workspace activity tools still fold into the turn-activity summary.
    /// </summary>
    public bool ShowToolCalls { get; set; } = true;

    /// <summary>
    /// When true, a command / file-write activity item that is still running auto-expands to
    /// show live output. Default false: running items stay folded and the user opens them.
    /// Read per timeline mount, so a change applies on the next session switch or chat reload.
    /// </summary>
    public bool AutoExpandRunningTools { get; set; }

    /// <summary>
    /// Master rollback switch for the session-switch fast path (C# replay cache + per-session chat
    /// snapshot). False restores the pre-optimization switch path end to end.
    /// </summary>
    public bool FastSessionSwitch { get; set; } = true;

    /// <summary>
    /// Reuse the serialized chat replay shards when switching back to a recently rendered session.
    /// Granular rollback switch for the C# replay cache: false restores the pre-cache replay path.
    /// </summary>
    public bool CacheReplayEvents { get; set; } = true;

    /// <summary>
    /// Preserve per-session composer drafts and chat scroll position across session switches.
    /// Rollback switch for the Phase-3 UX work: false restores clearing the composer and scrolling
    /// to the bottom on every switch.
    /// </summary>
    public bool PreserveSessionUiState { get; set; } = true;

    /// <summary>
    /// Max number of session-scoped workspace pane bags (Terminal/Browser tabs) retained in memory.
    /// Displayed and running-turn sessions are never evicted. Default aligns with SessionUiCache.
    /// </summary>
    public int WorkspacePaneCacheCapacity { get; set; } = 4;

    /// <summary>
    /// Build authoritative chat replays off-screen and swap them in once, so turn-end / session
    /// reloads do not blank <c>#messages</c> mid-render. False restores the legacy
    /// <c>resetTimeline</c> path that clears the visible tree before replaying.
    /// </summary>
    public bool ChatRenderAtomicReplay { get; set; } = true;

    /// <summary>
    /// When true, <c>FinalizeTurn</c> still runs an authoritative full-timeline replay after the
    /// live surface is sealed. Default false keeps the live-sealed tree (no end-of-turn
    /// <c>replaceChildren</c> flash). Session switch / theme rebuild paths are unchanged.
    /// </summary>
    public bool ChatRenderTurnEndReplay { get; set; }

    /// <summary>
    /// Last durable chat session the user had open. Restored on cold start so the shell opens the
    /// previous conversation instead of an empty New Chat.
    /// </summary>
    public string? LastActiveSessionId { get; set; }
}
