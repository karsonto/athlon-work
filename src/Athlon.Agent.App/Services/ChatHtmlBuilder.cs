using System.Net;
using System.Text;
using System.Text.Json;
using Athlon.Agent.App.Resources;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services;

/// <summary>构建 WebChatView 外壳 HTML；静态 shell CSS/JS 经 athlon.chat.assets 虚拟主机加载。</summary>
public sealed class ChatHtmlBuilder
{
    public string BuildShellHtml(
        string? ssoDisplayName = null,
        bool ttsEnabled = false,
        bool atomicReplay = true,
        string viewMode = "chat")
    {
        var assets = ChatMarkdownAssets.VirtualBaseUrl;
        var cache = ChatMarkdownAssets.AssetCacheQuery;
        var modeLiteral = JsonSerializer.Serialize(string.IsNullOrWhiteSpace(viewMode) ? "chat" : viewMode);
        return "<!DOCTYPE html><html><head>" +
            "<meta charset=\"utf-8\"/>" +
            "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1.0\"/>" +
            $"<link rel=\"stylesheet\" href=\"{assets}{ChatMarkdownAssets.GetHighlightStylesheet()}{cache}\"/>" +
            "<style id=\"chat-theme-tokens\">" + GetThemeTokenStyles() + "</style>" +
            "<style id=\"chat-code-syntax\">" + GetCodeSyntaxOverrideStyles() + "</style>" +
            $"<link rel=\"stylesheet\" href=\"{assets}chat-app.css{cache}\"/>" +
            "</head><body><div id=\"chat-root\"></div>" +
            $"<script>window.__chatView={modeLiteral};</script>" +
            "<script>" + BuildI18nBootstrapScript() + "</script>" +
            "<script>" + BuildAssetConfigScript(atomicReplay) + "</script>" +
            "<script>" + BuildTtsConfigScript(ttsEnabled) + "</script>" +
            $"<script type=\"module\" src=\"{assets}chat-app.js{cache}\"></script>" +
            "</body></html>";
    }

    /// <summary>Updates chat theme tokens in-place so theme switches do not reload the timeline.</summary>
    public string BuildThemeUpdateScript()
    {
        var highlightHref = $"{ChatMarkdownAssets.VirtualBaseUrl}{ChatMarkdownAssets.GetHighlightStylesheet()}{ChatMarkdownAssets.AssetCacheQuery}";
        var tokensB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(GetThemeTokenStyles()));
        var syntaxB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(GetCodeSyntaxOverrideStyles()));
        return
            "applyThemeUpdate(" +
            JsonSerializer.Serialize(highlightHref) +
            ", " +
            JsonSerializer.Serialize(tokensB64) +
            ", " +
            JsonSerializer.Serialize(syntaxB64) +
            ");" +
            "if(window.__chatAssets){window.__chatAssets.theme=" +
            JsonSerializer.Serialize(ThemeHtmlStyles.GetMermaidPalette().MermaidTheme) +
            ";}" +
            "if(typeof refreshMermaidTheme==='function'){refreshMermaidTheme();}";
    }

    public string BuildDocumentHtml(
        IReadOnlyList<ChatMessageViewModel> messages,
        bool showToolCalls = false,
        string? ssoDisplayName = null,
        bool ttsEnabled = false,
        bool atomicReplay = true)
    {
        const string footer = "</body></html>";
        var shell = BuildShellHtml(ssoDisplayName, ttsEnabled, atomicReplay);
        if (!shell.EndsWith(footer, StringComparison.Ordinal))
        {
            return shell;
        }

        var eventsJson = ChatEventSerializer.SerializeEventsToJsonArray(
            ChatEventSerializer.BuildReplayEvents(messages, showToolCalls));
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(eventsJson));
        var replayScript =
            "<script>\n" +
            "(function(){\n" +
            "  try {\n" +
            "    var binary = atob(\"" + payload + "\");\n" +
            "    var bytes = new Uint8Array(binary.length);\n" +
            "    for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);\n" +
            "    replayEvents(JSON.parse(new TextDecoder('utf-8').decode(bytes)));\n" +
            "  } catch (e) {\n" +
            "    console.error(\"replayEvents failed\", e);\n" +
            "  }\n" +
            "})();\n" +
            "</script>\n" +
            footer;

        return shell[..^footer.Length] + replayScript;
    }

    public string BuildI18nUpdateScript()
    {
        var i18nJson = JsonSerializer.Serialize(BuildChatI18n());
        return "window.__chatI18n=" + i18nJson + ";if(typeof applyChatI18n==='function')applyChatI18n();";
    }

    private static string BuildI18nBootstrapScript() =>
        "window.__chatI18n=" + JsonSerializer.Serialize(BuildChatI18n()) + ";";

    /// <summary>
    /// Hands the timeline the lazy-load coordinates for the bundled Mermaid runtime plus the
    /// Mermaid theme name, so diagrams can render offline without touching the shell startup path.
    /// </summary>
    private static string BuildAssetConfigScript(bool atomicReplay = true) =>
        "window.__chatAssets=" + JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mermaidBase"] = ChatMarkdownAssets.MermaidVirtualBaseUrl,
            ["mermaid"] = ChatMarkdownAssets.MermaidScriptFileName,
            ["cache"] = ChatMarkdownAssets.AssetCacheQuery,
            ["theme"] = ThemeHtmlStyles.GetMermaidPalette().MermaidTheme,
            // "1" / "0" — the chat bundle treats anything other than "0"/false as enabled.
            ["atomicReplay"] = atomicReplay ? "1" : "0",
        }) + ";";

    /// <summary>
    /// Publishes the read-aloud capability flag to the timeline. Deliberately carries no endpoint,
    /// model, voice, or API key: synthesis happens in the desktop process, so the page only needs to
    /// know whether the button should exist.
    /// </summary>
    public static string BuildTtsConfigScript(bool enabled) =>
        "window.__chatTts=" + JsonSerializer.Serialize(new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["enabled"] = enabled,
        }) + ";if(typeof applyChatTtsConfig==='function')applyChatTtsConfig();";

    private static IReadOnlyDictionary<string, string> BuildChatI18n() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["copy"] = Strings.Get("Chat_Copy"),
            ["copied"] = Strings.Get("Chat_Copied"),
            ["download"] = Strings.Get("Chat_Download"),
            ["downloadMarkdown"] = Strings.Get("Chat_DownloadMarkdown"),
            ["downloadWord"] = Strings.Get("Chat_DownloadWord"),
            ["fork"] = Strings.Get("Chat_Fork"),
            ["delete"] = Strings.Get("Chat_Delete"),
            ["edit"] = Strings.Get("Chat_Edit"),
            ["regenerate"] = Strings.Get("Chat_Regenerate"),
            ["quote"] = Strings.Get("Chat_Quote"),
            ["jumpToLatest"] = Strings.Get("Chat_JumpToLatest"),
            ["findInChat"] = Strings.Get("Chat_FindInChat"),
            ["expandComposer"] = Strings.Get("Chat_ExpandComposer"),
            ["collapseComposer"] = Strings.Get("Chat_CollapseComposer"),
            ["play"] = Strings.Get("Chat_Play"),
            ["stop"] = Strings.Get("Chat_Stop"),
            ["playing"] = Strings.Get("Chat_Playing"),
            ["ttsFailed"] = Strings.Get("Chat_TtsFailed"),
            ["preview"] = Strings.Get("Markdown_PreviewButton"),
            ["code"] = Strings.Get("Chat_Code"),
            ["thinking"] = Strings.Get("Chat_Thinking"),
            ["thought"] = Strings.Get("Chat_Thought"),
            ["seconds"] = Strings.Get("Chat_Seconds"),
            ["welcomeTitle"] = Strings.Get("Chat_WelcomeTitle"),
            ["welcomeTitleWithName"] = Strings.Get("Chat_WelcomeTitleWithName"),
            ["welcomeDescription"] = Strings.Get("Chat_WelcomeDescription"),
            ["modelSetupTitle"] = Strings.Get("Chat_ModelSetupTitle"),
            ["modelSetupBody"] = Strings.Get("Chat_ModelSetupBody"),
            ["modelSetupConfigure"] = Strings.Get("Chat_ModelSetupConfigure"),
            ["approvalTitle"] = Strings.Get("Chat_ToolApprovalTitle"),
            ["approvalDescription"] = Strings.Get("Chat_ToolApprovalDescription"),
            ["approvalPending"] = Strings.Get("Chat_ToolApprovalPending"),
            ["approve"] = Strings.Get("Chat_ToolApprovalApprove"),
            ["deny"] = Strings.Get("Chat_ToolApprovalDeny"),
            ["allowedStatus"] = Strings.Get("Chat_ToolApprovalAllowedStatus"),
            ["deniedStatus"] = Strings.Get("Chat_ToolApprovalDeniedStatus"),
            ["approved"] = Strings.Get("Chat_ToolApprovalApproved"),
            ["denied"] = Strings.Get("Chat_ToolApprovalDenied"),
            ["filesChangedOne"] = Strings.Get("Chat_FilesChangedOne"),
            ["filesChangedMany"] = Strings.Get("Chat_FilesChangedMany"),
            ["filesChangedReview"] = Strings.Get("Chat_FilesChangedReview"),
            ["filesChangedShowMore"] = Strings.Get("Chat_FilesChangedShowMore"),
            ["editedFilesOne"] = Strings.Get("Chat_EditedFilesOne"),
            ["editedFilesMany"] = Strings.Get("Chat_EditedFilesMany"),
            ["exploredFilesOne"] = Strings.Get("Chat_ExploredFilesOne"),
            ["exploredFilesMany"] = Strings.Get("Chat_ExploredFilesMany"),
            ["subagentExploringOne"] = Strings.Get("Chat_SubagentExploringOne"),
            ["subagentExploringMany"] = Strings.Get("Chat_SubagentExploringMany"),
            ["subagentWaiting"] = Strings.Get("Chat_SubagentWaiting"),
            ["subagentStop"] = Strings.Get("Chat_SubagentStop"),
            ["subagentStopped"] = Strings.Get("Chat_SubagentStopped"),
            ["subagentVerbSearching"] = Strings.Get("Chat_SubagentVerbSearching"),
            ["subagentVerbReading"] = Strings.Get("Chat_SubagentVerbReading"),
            ["subagentVerbExploring"] = Strings.Get("Chat_SubagentVerbExploring"),
            ["subagentVerbRunning"] = Strings.Get("Chat_SubagentVerbRunning"),
            ["subagentVerbWriting"] = Strings.Get("Chat_SubagentVerbWriting"),
            ["searchesOne"] = Strings.Get("Chat_SearchesOne"),
            ["searchesMany"] = Strings.Get("Chat_SearchesMany"),
            ["commandsOne"] = Strings.Get("Chat_CommandsOne"),
            ["commandsMany"] = Strings.Get("Chat_CommandsMany"),
            ["thoughtsOne"] = Strings.Get("Chat_ThoughtsOne"),
            ["thoughtsMany"] = Strings.Get("Chat_ThoughtsMany"),
            ["thoughtWithDuration"] = Strings.Get("Chat_ThoughtWithDuration"),
            ["workedFor"] = Strings.Get("Chat_WorkedFor"),
            ["toolsUsedOne"] = Strings.Get("Chat_ToolsUsedOne"),
            ["toolsUsedMany"] = Strings.Get("Chat_ToolsUsedMany"),
            ["expandAll"] = Strings.Get("Chat_ExpandAll"),
            ["collapseAll"] = Strings.Get("Chat_CollapseAll"),
            ["responseDuration"] = Strings.Get("Chat_ResponseDuration"),
            ["unmodifiedLines"] = Strings.Get("Chat_UnmodifiedLines"),
            ["noDiffAvailable"] = Strings.Get("Chat_NoDiffAvailable"),
            ["planClarifyTitle"] = Strings.Get("Plan_ClarifyCardTitle"),
            ["planClarifyNotes"] = Strings.Get("Plan_ClarifyNotesPlaceholder"),
            ["planClarifySubmit"] = Strings.Get("Plan_ClarifySubmit"),
            ["planClarifyAnswered"] = Strings.Get("Plan_ClarifyAnswered"),
            ["clarifyAnswerTitle"] = Strings.Get("Chat_ClarifyAnswerTitle"),
            ["clarifyAnswerNotes"] = Strings.Get("Chat_ClarifyAnswerNotes"),
            ["clarifyAnswerUnanswered"] = Strings.Get("Chat_ClarifyAnswerUnanswered"),
            ["planReadyTitle"] = Strings.Get("Plan_ReadyCardTitle"),
            ["planTodosHeading"] = Strings.Get("Plan_TodosHeading"),
            ["planBuilt"] = Strings.Get("Plan_BuiltBadge"),
            ["planBuild"] = Strings.Get("Harness_PlanBuild"),
            ["planRevise"] = Strings.Get("Harness_PlanRevise"),
            ["teamsTraceOpen"] = Strings.Get("Teams_TraceBubbleLabel"),
            ["askUserTitle"] = Strings.Get("AskUser_Title"),
            ["askUserNotes"] = Strings.Get("AskUser_NotesPlaceholder"),
            ["askUserSubmit"] = Strings.Get("AskUser_Submit"),
            ["askUserCancel"] = Strings.Get("AskUser_Cancel"),
        };

    private static string BuildEmptyStateHtml(string? ssoDisplayName)
    {
        // Welcome copy lives in the WPF centered composer hero; keep a hook for JS visibility updates.
        _ = ssoDisplayName;
        return "<div id=\"empty-state\" class=\"empty-state\" aria-hidden=\"true\"></div>";
    }

    private static string GetThemeTokenStyles()
    {
        var isLight = AppThemeManager.CurrentKind == AppThemeKind.Light;
        var chrome = AppThemeManager.Current.Chrome;
        var fileIcons = AppThemeManager.Current.FileIcons;
        var md = ThemeHtmlStyles.GetMarkdownPalette(assistantTone: true);
        var scrollThumb = AppThemeColor.ToRgba(chrome.ScrollThumb, chrome.ScrollThumbOpacity);

        return $$"""
            :root {
              --chat-bg: {{AppThemeColor.ToHex(chrome.ChatBackgroundTop)}};
              --assistant-text: {{AppThemeColor.ToHex(chrome.Text)}};
              --scroll-thumb: {{scrollThumb}};
              --user-bubble: {{AppThemeColor.ToHex(chrome.UserBubble)}};
              --user-bubble-text: {{AppThemeColor.ToHex(chrome.Text)}};
              --file-chip-bg: {{AppThemeColor.ToHex(chrome.AtCompletionFileBadgeBg)}};
              --file-chip-border: {{AppThemeColor.ToHex(chrome.AtCompletionFileBadgeBorder)}};
              --file-chip-text: {{AppThemeColor.ToHex(chrome.AtCompletionFileBadgeText)}};
              --skill-chip-bg: {{AppThemeColor.ToHex(chrome.AtCompletionSkillBadgeBg)}};
              --skill-chip-border: {{AppThemeColor.ToHex(chrome.AtCompletionSkillBadgeBorder)}};
              --skill-chip-text: {{AppThemeColor.ToHex(chrome.AtCompletionSkillBadgeText)}};
              --mcp-chip-bg: {{AppThemeColor.ToHex(chrome.AtCompletionMcpBadgeBg)}};
              --mcp-chip-border: {{AppThemeColor.ToHex(chrome.AtCompletionMcpBadgeBorder)}};
              --mcp-chip-text: {{AppThemeColor.ToHex(chrome.AtCompletionMcpBadgeText)}};
              --file-icon-placeholder: {{AppThemeColor.ToHex(fileIcons.Placeholder)}};
              --file-icon-folder: {{AppThemeColor.ToHex(fileIcons.Folder)}};
              --file-icon-file: {{AppThemeColor.ToHex(fileIcons.File)}};
              --file-icon-csharp: {{AppThemeColor.ToHex(fileIcons.CSharp)}};
              --file-icon-project: {{AppThemeColor.ToHex(fileIcons.Project)}};
              --file-icon-solution: {{AppThemeColor.ToHex(fileIcons.Solution)}};
              --file-icon-markdown: {{AppThemeColor.ToHex(fileIcons.Markdown)}};
              --file-icon-json: {{AppThemeColor.ToHex(fileIcons.Json)}};
              --file-icon-xml: {{AppThemeColor.ToHex(fileIcons.Xml)}};
              --file-icon-html: {{AppThemeColor.ToHex(fileIcons.Html)}};
              --file-icon-css: {{AppThemeColor.ToHex(fileIcons.Css)}};
              --file-icon-javascript: {{AppThemeColor.ToHex(fileIcons.JavaScript)}};
              --file-icon-typescript: {{AppThemeColor.ToHex(fileIcons.TypeScript)}};
              --file-icon-python: {{AppThemeColor.ToHex(fileIcons.Python)}};
              --file-icon-shell: {{AppThemeColor.ToHex(fileIcons.Shell)}};
              --file-icon-git: {{AppThemeColor.ToHex(fileIcons.Git)}};
              --file-icon-yaml: {{AppThemeColor.ToHex(fileIcons.Yaml)}};
              --file-icon-docker: {{AppThemeColor.ToHex(fileIcons.Docker)}};
              --file-icon-image: {{AppThemeColor.ToHex(fileIcons.Image)}};
              --file-icon-msbuild: {{AppThemeColor.ToHex(fileIcons.MsBuild)}};
              --file-icon-config: {{AppThemeColor.ToHex(fileIcons.Config)}};
              --reasoning-border: {{(isLight ? "rgba(221,214,254,0.7)" : "rgba(139,92,246,0.25)")}};
              --reasoning-bg: {{(isLight ? "rgba(245,243,255,0.5)" : "rgba(46,16,101,0.3)")}};
              --reasoning-ring: {{(isLight ? "rgba(237,233,254,0.6)" : "rgba(139,92,246,0.15)")}};
              --reasoning-summary: {{(isLight ? "#4C1D95" : "#EDE9FE")}};
              --reasoning-text: {{(isLight ? "#334155" : "#D4D4D8")}};
              --subtle-text: {{AppThemeColor.ToHex(chrome.SubtleText)}};
              --disabled-text: {{AppThemeColor.ToHex(chrome.DisabledText)}};
              --border: {{AppThemeColor.ToHex(chrome.Border)}};
              --border-strong: {{AppThemeColor.ToHex(chrome.BorderHover)}};
              --panel: {{AppThemeColor.ToHex(chrome.Panel)}};
              --panel-alt: {{AppThemeColor.ToHex(chrome.PanelAlt)}};
              --code-bg: {{AppThemeColor.ToHex(chrome.CodeBackground)}};
              --accent: {{AppThemeColor.ToHex(chrome.Accent)}};
              --accent-hover: {{AppThemeColor.ToHex(chrome.AccentHover)}};
              --accent-soft: {{AppThemeColor.ToRgba(chrome.Accent, isLight ? 0.12 : 0.2)}};
              --success: {{AppThemeColor.ToHex(chrome.Success)}};
              --success-soft: {{AppThemeColor.ToRgba(chrome.Success, isLight ? 0.1 : 0.16)}};
              --danger: {{AppThemeColor.ToHex(chrome.Danger)}};
              --danger-soft: {{AppThemeColor.ToRgba(chrome.Danger, isLight ? 0.1 : 0.16)}};
              --warning: {{AppThemeColor.ToHex(chrome.Warning)}};
              --warning-soft: {{AppThemeColor.ToRgba(chrome.Warning, isLight ? 0.12 : 0.16)}};
              --shadow-color: {{(isLight ? "rgba(15,23,42,0.08)" : "rgba(0,0,0,0.45)")}};
              /* Composer generating border shine — silver on dark, graphite on light. */
              --composer-shine-border: {{(isLight ? "rgba(24,24,27,0.14)" : "rgba(255,255,255,0.08)")}};
              --composer-shine-ring: {{(isLight ? "rgba(24,24,27,0.06)" : "rgba(255,255,255,0.03)")}};
              --composer-shine-soft: {{(isLight ? "rgba(24,24,27,0.05)" : "rgba(255,255,255,0.04)")}};
              --composer-shine-mid: {{(isLight ? "rgba(63,63,70,0.40)" : "rgba(200,210,225,0.35)")}};
              --composer-shine-core: {{(isLight ? "rgba(24,24,27,0.88)" : "rgba(255,255,255,0.92)")}};
              --composer-shine-bright: {{(isLight ? "rgba(82,82,91,0.55)" : "rgba(210,220,235,0.45)")}};
              --composer-shine-tail: {{(isLight ? "rgba(24,24,27,0.08)" : "rgba(255,255,255,0.06)")}};
              --composer-shine-glow: {{(isLight ? "rgba(39,39,42,0.28)" : "rgba(255,255,255,0.18)")}};
              --composer-shine-glow-opacity: {{(isLight ? "0.85" : "0.7")}};
              --color-scheme: {{(isLight ? "light" : "dark")}};
              --tool-thinking-bg: {{AppThemeColor.ToHex(chrome.ToolThinkingBg)}};
              --tool-thinking-text: {{AppThemeColor.ToHex(chrome.ToolThinkingText)}};
              --tool-success-bg: {{AppThemeColor.ToHex(chrome.ToolSuccessBg)}};
              --tool-success-text: {{AppThemeColor.ToHex(chrome.ToolSuccessText)}};
              --tool-failure-bg: {{AppThemeColor.ToHex(chrome.ToolFailureBg)}};
              --tool-failure-text: {{AppThemeColor.ToHex(chrome.ToolFailureText)}};
              --diff-add-bg: {{AppThemeColor.ToRgba(chrome.Success, 0.12)}};
              --diff-del-bg: {{AppThemeColor.ToRgba(chrome.Danger, 0.12)}};
              --diff-add-text: {{AppThemeColor.ToHex(chrome.Success)}};
              --diff-del-text: {{AppThemeColor.ToHex(chrome.Danger)}};
              --md-link: {{md.LinkColor}};
              --md-inline-code-bg: {{md.InlineCodeBackground}};
              --md-text: {{md.TextColor}};
              --md-code-block-border: {{md.CodeBlockBorder}};
              --md-code-block-bg: {{md.CodeBlockBackground}};
              --md-code-header: {{md.CodeHeaderColor}};
              --md-code-btn-border: {{md.CodeButtonBorder}};
              --md-code-btn-bg: {{md.CodeButtonBackground}};
              --md-code-btn-color: {{md.CodeButtonColor}};
              --md-code-pre: {{md.CodePreColor}};
              --md-table-border: {{md.TableBorder}};
              --md-table-header-bg: {{md.TableHeaderBackground}};
              --md-blockquote-color: {{md.BlockquoteColor}};
              --md-blockquote-bg: {{md.BlockquoteBackground}};
            }
            """;
    }

    private static string GetCodeSyntaxOverrideStyles()
    {
        if (AppThemeManager.CurrentKind == AppThemeKind.Light)
        {
            return """
                .code-block pre,
                .code-block pre code,
                .code-block pre code.hljs {
                  color: #24292F !important;
                  background: #F8FAFC !important;
                }
                .code-block .hljs-comment,
                .code-block .hljs-quote {
                  color: #57606A !important;
                }
                .code-block .hljs-keyword,
                .code-block .hljs-selector-tag,
                .code-block .hljs-subst {
                  color: #CF222E !important;
                }
                .code-block .hljs-string,
                .code-block .hljs-doctag,
                .code-block .hljs-regexp {
                  color: #0A3069 !important;
                }
                .code-block .hljs-title,
                .code-block .hljs-section,
                .code-block .hljs-selector-id {
                  color: #8250DF !important;
                }
                .code-block .hljs-variable,
                .code-block .hljs-template-variable,
                .code-block .hljs-attribute,
                .code-block .hljs-name {
                  color: #953800 !important;
                }
                .code-block .hljs-number,
                .code-block .hljs-literal,
                .code-block .hljs-type,
                .code-block .hljs-built_in,
                .code-block .hljs-builtin-name,
                .code-block .hljs-symbol,
                .code-block .hljs-bullet {
                  color: #0550AE !important;
                }
                """;
        }

        // Dark: black canvas, near-white default text, VS Code–like token colors.
        return """
            .code-block,
            .code-block pre,
            .code-block pre code,
            .code-block pre code.hljs {
              color: #F5F5F5 !important;
              background: #000000 !important;
            }
            .code-block-header {
              background: #0A0A0A !important;
              border-bottom-color: rgba(255, 255, 255, 0.12) !important;
              color: #A3A3A3 !important;
            }
            .code-block .hljs-comment,
            .code-block .hljs-quote {
              color: #6A9955 !important;
            }
            .code-block .hljs-keyword,
            .code-block .hljs-selector-tag,
            .code-block .hljs-subst {
              color: #C586C0 !important;
            }
            .code-block .hljs-string,
            .code-block .hljs-doctag,
            .code-block .hljs-regexp {
              color: #CE9178 !important;
            }
            .code-block .hljs-title,
            .code-block .hljs-section,
            .code-block .hljs-selector-id,
            .code-block .hljs-function .hljs-title {
              color: #DCDCAA !important;
            }
            .code-block .hljs-variable,
            .code-block .hljs-template-variable,
            .code-block .hljs-attribute,
            .code-block .hljs-name,
            .code-block .hljs-attr {
              color: #9CDCFE !important;
            }
            .code-block .hljs-number,
            .code-block .hljs-literal,
            .code-block .hljs-type,
            .code-block .hljs-built_in,
            .code-block .hljs-builtin-name,
            .code-block .hljs-symbol,
            .code-block .hljs-bullet {
              color: #B5CEA8 !important;
            }
            .code-block .hljs-meta,
            .code-block .hljs-meta .hljs-keyword {
              color: #569CD6 !important;
            }
            .code-block .hljs-deletion {
              color: #F85149 !important;
            }
            .code-block .hljs-addition {
              color: #3FB950 !important;
            }
            """;
    }

}
