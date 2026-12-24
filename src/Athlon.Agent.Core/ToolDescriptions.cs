namespace Athlon.Agent.Core;

/// <summary>
/// Shared ToolDefinition.Description strings for local and SSH twins.
/// Keep schema-level contracts here; workflow / decision trees live in prompt sections.
/// </summary>
public static class ToolDescriptions
{
    public const string FileRead =
        "Read file content exactly as stored on disk. Body has no line-number prefixes; "
        + "line numbers appear only in the footer (start_line, end_line, next_start_line). "
        + "Use 1-based start_line/end_line for chunks; when truncated:true or next_start_line is set, "
        + "continue from that line. file_edit old_text must copy this body, not a line-number prefix.";

    public static string FileEdit(long maxFileEditBytes) =>
        "Replace one span of text in an EXISTING file (use file_write to create a file). "
        + "old_text is matched literally, including case, indentation and spaces, against the file body as read shows it. "
        + "It must occur exactly once: if it appears several times the call fails and lists the line numbers, "
        + "so add neighbouring lines to make it unique, or set replace_all=true to change every occurrence. "
        + "Line breaks: write \\n in old_text and new_text even if the file uses \\r\\n; new_text is written with the file's own line endings. "
        + "new_text replaces old_text verbatim (give it the indentation it needs); \"\" deletes the span. "
        + "Accidentally copied read-style 'N|' line prefixes are stripped from both old_text and new_text. "
        + $"Files over {maxFileEditBytes / 1024} KiB are rejected; use apply_patch. "
        + "Prefer apply_patch when old_text would be >= 5 lines, or for several separate changes in one file (one patch with multiple hunks). "
        + "On 'Text not found': re-read that region with read and copy it exactly; do not retry from memory.";

    public const string FileEditOldTextParameter =
        "Exact text currently in the file, copied from read; must be unique unless replace_all is true";

    public const string FileEditNewTextParameter = "Text that replaces old_text verbatim; \"\" deletes old_text";

    public const string FileEditReplaceAllParameter = "Replace every occurrence of old_text instead of requiring exactly one";

    public const string ApplyPatchPatchParameter = "Patch text from '*** Begin Patch' to '*** End Patch' (or a unified diff)";

    public const string ApplyPatchPathParameter =
        "Optional workspace-relative path; when set, only the sections for this file are applied";

    public const string FileWrite =
        "Create a new file, or replace an existing file's ENTIRE content with `content` (nothing is merged with the old text). "
        + "`content` must be a non-empty JSON string holding the complete file body; parent directories are created. "
        + "To change part of an existing file use file_edit or apply_patch instead: rewriting a whole file wastes tokens and risks dropping code. "
        + "Put `path` before `content` in the arguments so a truncated stream still keeps the path. "
        + "For a large new file (long HTML/JS), write a short skeleton first, then extend it with file_edit or apply_patch.";

    public static string GrepFiles(int maxFilesToScan, int maxMatches) =>
        "Search file contents. Literal matching by default (case-insensitive); set regex true for .NET regular expressions. "
        + $"Scans up to {maxFilesToScan} files, returns up to {maxMatches} matches.";

    public const string ApplyPatch =
        "Edit, create, delete or rename files with a patch. Preferred format:\n"
        + "*** Begin Patch\n"
        + "*** Update File: src/app.py\n"
        + "@@ def handler(request):\n"
        + "     if not request:\n"
        + "-        return None\n"
        + "+        return error()\n"
        + "     return ok()\n"
        + "*** End Patch\n"
        + "Hunk lines: every line starts with exactly one prefix: ' ' unchanged context, '-' remove, '+' add. "
        + "Copy context and '-' lines from the current file; matching tolerates only leading/trailing whitespace and typographic quotes/dashes/spaces. "
        + "Give about 3 unchanged lines above and below each change: the FIRST matching location is used, so short context can hit the wrong place. "
        + "'+' lines are inserted exactly as written, including indentation.\n"
        + "Anchors: '@@ <line>' names a line in the file (e.g. a function or class signature) to search after; it is NOT a line number. "
        + "Stack anchors ('@@ class A' then '@@ def f') to narrow the search. "
        + "A hunk with only '+' lines is inserted directly below its anchor line, or appended at the end of the file when it has no anchor. "
        + "'*** End of File' after a hunk pins it to the end of the file.\n"
        + "Files: put all hunks for one file under one '*** Update File' header, in file order (repeated Update sections for the same file are applied one after another). "
        + "'*** Add File: path' then '+' lines creates a file (fails if it exists). '*** Delete File: path' takes no lines. "
        + "'*** Move to: new/path' directly after an Update header renames the file. A path may not be added, deleted or moved by two sections.\n"
        + "Unified diffs (--- a/x, +++ b/x, @@ -l,n +l,n @@) are also accepted. The optional `path` argument applies only that file's sections.\n"
        + "Result: all-or-nothing; if any hunk fails nothing is written and the error shows the lines that were not found, so re-read the file and regenerate the patch. "
        + "If every change is already present the result is 'Already applied'. "
        + "Untouched lines keep their line endings; new lines use the file's dominant line ending.";

    public static string GlobFiles(int maxMatches) =>
        "Find files by name using a glob pattern (recursive with **, respects workspace ignore rules). "
        + "Supports ** and {a,b} brace expansions. Directories are suffixed with /. "
        + $"Matching is case-insensitive. Returns up to {maxMatches} matches.";

    public static string ExecuteCommandLocal(int defaultBlockUntilMs, int defaultTimeoutSeconds, int maxTimeoutSeconds) =>
        "Run or control a shell command (user approval required for action=run). "
        + "PowerShell is disabled by group policy on this machine: always use cmd.exe syntax; never invoke `powershell -Command`. "
        + "Windows has no head/grep: use findstr, type, and more instead. "
        + "action=run (default): start a command; Console I/O prefers UTF-8 (chcp 65001). "
        + $"block_until_ms (default {defaultBlockUntilMs}, 0 = return as soon as the process starts) only returns control. "
        + "A still-running process stays in the background until it exits, timeout, or execute_command action=kill. "
        + "action=await: wait/read status for a background command_id; action=kill: stop it. "
        + $"Default timeout {defaultTimeoutSeconds}s (max {maxTimeoutSeconds}s) stops the process; it does not end the agent turn.";

    public static string ExecuteCommandSandbox(int defaultTimeoutSeconds, int maxTimeoutSeconds) =>
        "Execute a shell command inside the sandbox container (user approval required). "
        + "The sandbox is a Linux (Debian) container with bash — use Linux/shell semantics, "
        + "NOT Windows cmd.exe (no dir, findstr, chcp; use ls, grep, forward-slash paths). "
        + "Available tooling includes Python 3.12, Node 24, Java 8 and Chromium. "
        + "Console I/O is UTF-8. "
        + "Commands always run to completion or timeout (no background mode). "
        + $"Default timeout {defaultTimeoutSeconds}s (max {maxTimeoutSeconds}s) stops the process; it does not end the agent turn.";

    public const string TodoWrite =
        "Create or update the session task list. "
        + "Pass todos as an array of objects with id, content, and status "
        + "(pending, in_progress, completed, cancelled). "
        + "Use stable kebab-case ids (e.g. verify-compile). Keep content as one verifiable step. "
        + "Every item must include non-empty id, content, and status even when merge=true only updates an existing item's status. "
        + "Prefer at most one in_progress item at a time. "
        + "Set merge=false to replace the full list (first write); merge=true to update existing items by id.";

    public const string AskUser =
        "Ask the user 1–5 multiple-choice questions (each with at least two concrete options). "
        + "Schema: top-level questions[] where each question has id, prompt, options (each item has id and label) and optional allow_multiple. "
        + "Top-level boolean allow_free_text (default true) lets the user add free-text notes; do not put allow_free_text inside a question object.";

    public const string ComputerObserve =
        "Capture the desktop: screenshot, frame_id, foreground window, cursor, display geometry, and an optional bounded UI Automation tree. "
        + "Nodes carry physical bounds and image_bounds relative to the screenshot. "
        + "Defaults to the monitor under the cursor; pass monitor_index or window_title to target a display or app.";

    public const string ComputerInteract =
        "Perform exactly one desktop action against a fresh frame_id. "
        + "Prefer element_id (host acts through the control). "
        + "Use image_x/image_y for canvas or self-drawn targets; right_click and drag require them. "
        + "Returns a post-action screenshot and a new frame_id.";

    public const string BrowserScreenshot =
        "Capture the open Browser tab (visible area by default). "
        + "Set full_page true for the whole document (clipped at 16384 CSS pixels). "
        + "Result includes screenshot_file (cite name) and screenshot_path (on-disk absolute path).";
}
