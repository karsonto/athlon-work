namespace Athlon.Agent.Core.Tools;

/// <summary>Canonical public Agent tool names (advertised / allow-listed surface).</summary>
public static class ToolNames
{
    public const string FileList = "file_list";
    public const string FileRead = "file_read";
    public const string FileWrite = "file_write";
    public const string FileEdit = "file_edit";
    public const string ApplyPatch = "apply_patch";
    public const string GrepFiles = "grep_files";
    public const string GlobFiles = "glob_files";

    public const string ExecuteCommand = "execute_command";

    public const string BrowserTabs = "browser_tabs";
    public const string BrowserNavigate = "browser_navigate";
    public const string BrowserScreenshot = "browser_screenshot";
    public const string BrowserGetPageInfo = "browser_get_page_info";
    public const string BrowserAriaQuery = "browser_aria_query";
    public const string BrowserAriaInteract = "browser_aria_interact";
    public const string BrowserWaitForAria = "browser_wait_for_aria";
    public const string BrowserDevTools = "browser_devtools";
    public const string BrowserRecording = "browser_recording";

    public const string TerminalOpen = "terminal_open";
    public const string TerminalSendInput = "terminal_send_input";
    public const string TerminalRead = "terminal_read";

    public const string McpSearch = "mcp_search";
    public const string McpDescribe = "mcp_describe";
    public const string McpCall = "mcp_call";
    public const string McpRefreshCatalog = "mcp_refresh_catalog";

    public const string Memory = "memory";
    public const string Session = "session";
    public const string Subagent = "subagent";

    public const string KnowledgeSearch = "knowledge_search";
    public const string LoadSkillThroughPath = "load_skill_through_path";
    public const string AskUser = "ask_user";
    public const string TodoWrite = "todo_write";
    public const string PublishPlan = "publish_plan";
    public const string DiagnoseLogs = "diagnose_logs";

    public const string RoomShareFile = "room_share_file";

    public const string Cua = "cua";
    public const string CuaApiReference = "cua_get_api_reference";
    public const string CuaReset = "cua_reset";
}
