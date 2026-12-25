namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Canonical WebView2 shell RPC method names. Keep in sync with
/// <c>web/athlon-chat/src/protocol/methods.ts</c>.
/// </summary>
public static class WebBridgeMethods
{
    public static class Composer
    {
        public const string AcceptCompletion = "composer.acceptCompletion";
        public const string ClearContext = "composer.clearContext";
        public const string CloseCompletion = "composer.closeCompletion";
        public const string CompactContext = "composer.compactContext";
        public const string Complete = "composer.complete";
        public const string DebugAction = "composer.debugAction";
        public const string DeleteTaskPlan = "composer.deleteTaskPlan";
        public const string DropFiles = "composer.dropFiles";
        public const string EditMessage = "composer.editMessage";
        public const string GetRunOnMenu = "composer.getRunOnMenu";
        public const string GetState = "composer.getState";
        public const string GetToolAccessMenu = "composer.getToolAccessMenu";
        public const string InvokeRunOnItem = "composer.invokeRunOnItem";
        public const string InvokeToolAccessItem = "composer.invokeToolAccessItem";
        public const string OpenRunOnMenu = "composer.openRunOnMenu";
        public const string OpenToolAccessMenu = "composer.openToolAccessMenu";
        public const string PasteImageBase64 = "composer.pasteImageBase64";
        public const string PlanAction = "composer.planAction";
        public const string QuestionCancel = "composer.questionCancel";
        public const string QuestionSubmit = "composer.questionSubmit";
        public const string QueueRemove = "composer.queueRemove";
        public const string QueueSave = "composer.queueSave";
        public const string Regenerate = "composer.regenerate";
        public const string RemoveDocument = "composer.removeDocument";
        public const string RemoveImage = "composer.removeImage";
        public const string SelectAttachments = "composer.selectAttachments";
        public const string SelectMode = "composer.selectMode";
        public const string SelectTeam = "composer.selectTeam";
        public const string Send = "composer.send";
        public const string SetReasoningEffort = "composer.setReasoningEffort";
        public const string SetText = "composer.setText";
        public const string SpeechStart = "composer.speechStart";
        public const string SpeechStop = "composer.speechStop";
        public const string Stop = "composer.stop";
        public const string ToggleKnowledge = "composer.toggleKnowledge";
    }

    public static class Sidebar
    {
        public const string DeleteSession = "sidebar.deleteSession";
        public const string DeleteTaskPlan = "sidebar.deleteTaskPlan";
        public const string GetState = "sidebar.getState";
        public const string InstallUpdate = "sidebar.installUpdate";
        public const string LoadSession = "sidebar.loadSession";
        public const string Navigate = "sidebar.navigate";
        public const string NewSession = "sidebar.newSession";
        public const string NewSessionInWorkspace = "sidebar.newSessionInWorkspace";
        public const string OpenAthlonWeb = "sidebar.openAthlonWeb";
        public const string OpenChatRoom = "sidebar.openChatRoom";
        public const string OpenUpdateDialog = "sidebar.openUpdateDialog";
        public const string QueueRemove = "sidebar.queueRemove";
        public const string QueueSave = "sidebar.queueSave";
        public const string RenameSession = "sidebar.renameSession";
        public const string SsoLogout = "sidebar.ssoLogout";
        public const string StopSession = "sidebar.stopSession";
        public const string ToggleGroup = "sidebar.toggleGroup";
        public const string ToggleSidebar = "sidebar.toggleSidebar";
        public const string TogglePin = "sidebar.togglePin";
        public const string ToggleToolsNav = "sidebar.toggleToolsNav";
        public const string UpdateLater = "sidebar.updateLater";
        public const string UpdateRestart = "sidebar.updateRestart";
        public const string UpdateSkip = "sidebar.updateSkip";
    }

    public static class Shell
    {
        public const string CaptureWindow = "shell.captureWindow";
        public const string CopyCapturePng = "shell.copyCapturePng";
        public const string ErrorDismiss = "shell.errorDismiss";
        public const string ErrorResume = "shell.errorResume";
        public const string GetLayout = "shell.getLayout";
        public const string DismissNativeMenus = "shell.dismissNativeMenus";
        public const string NavigateChat = "shell.navigateChat";
        public const string OpenRecordWindow = "shell.openRecordWindow";
        public const string ReportNativeSlot = "shell.reportNativeSlot";
        public const string ReportRecordState = "shell.reportRecordState";
        public const string SaveCapturePng = "shell.saveCapturePng";
        public const string SaveCaptureVideo = "shell.saveCaptureVideo";
        public const string SetLayout = "shell.setLayout";
        public const string ToggleContextSidebar = "shell.toggleContextSidebar";
        public const string ToggleNavigationSidebar = "shell.toggleNavigationSidebar";
        public const string ToggleTheme = "shell.toggleTheme";
    }

    public static class Workspace
    {
        public const string ActivateMcp = "workspace.activateMcp";
        public const string CloseTab = "workspace.closeTab";
        public const string Configure = "workspace.configure";
        public const string DeleteNode = "workspace.deleteNode";
        public const string DownloadNode = "workspace.downloadNode";
        public const string ExpandNode = "workspace.expandNode";
        public const string GetState = "workspace.getState";
        public const string NavigateSkillHub = "workspace.navigateSkillHub";
        public const string OpenFile = "workspace.openFile";
        public const string OpenInExplorer = "workspace.openInExplorer";
        public const string OpenSkillsFolder = "workspace.openSkillsFolder";
        public const string OpenTab = "workspace.openTab";
        public const string SelectChangedFile = "workspace.selectChangedFile";
        public const string SelectTab = "workspace.selectTab";
        public const string SetSkillFilter = "workspace.setSkillFilter";
        public const string SetSkillsSection = "workspace.setSkillsSection";
        public const string ToggleMaximize = "workspace.toggleMaximize";
        public const string ToggleSkill = "workspace.toggleSkill";
        public const string UploadFiles = "workspace.uploadFiles";
    }

    public static class Settings
    {
        public const string CheckUpdate = "settings.checkUpdate";
        public const string ClearProfileLessons = "settings.clearProfileLessons";
        public const string ClearProfileUser = "settings.clearProfileUser";
        public const string ComputerUseGrants = "settings.computerUseGrants";
        public const string GetState = "settings.getState";
        public const string NavigateChat = "settings.navigateChat";
        public const string Patch = "settings.patch";
        public const string RevealSecret = "settings.revealSecret";
        public const string RevokeComputerUseGrant = "settings.revokeComputerUseGrant";
        public const string Save = "settings.save";
        public const string SecretStatus = "settings.secretStatus";
        public const string SetField = "settings.setField";
        public const string SetLanguage = "settings.setLanguage";
        public const string SetSecret = "settings.setSecret";
    }

    public static class Knowledge
    {
        public const string AddModule = "knowledge.addModule";
        public const string DeleteNode = "knowledge.deleteNode";
        public const string GetPreview = "knowledge.getPreview";
        public const string GetState = "knowledge.getState";
        public const string ImportFiles = "knowledge.importFiles";
        public const string NavigateChat = "knowledge.navigateChat";
        public const string RebuildGraph = "knowledge.rebuildGraph";
        public const string Refresh = "knowledge.refresh";
        public const string Reindex = "knowledge.reindex";
        public const string SaveModule = "knowledge.saveModule";
        public const string SelectNode = "knowledge.selectNode";
        public const string SetModuleDraft = "knowledge.setModuleDraft";
        public const string SetOptions = "knowledge.setOptions";
        public const string SetSearchQuery = "knowledge.setSearchQuery";
        public const string TestSearch = "knowledge.testSearch";
        public const string ViewGraph = "knowledge.viewGraph";
    }

    public static class SkillHub
    {
        public const string GetState = "skillhub.getState";
        public const string Install = "skillhub.install";
        public const string NavigateChat = "skillhub.navigateChat";
        public const string OpenInstalled = "skillhub.openInstalled";
        public const string Refresh = "skillhub.refresh";
        public const string Uninstall = "skillhub.uninstall";
    }

    public static class Teams
    {
        public const string AddWorker = "teams.addWorker";
        public const string Create = "teams.create";
        public const string CreateSample = "teams.createSample";
        public const string Delete = "teams.delete";
        public const string DeleteWorker = "teams.deleteWorker";
        public const string EnsureLoaded = "teams.ensureLoaded";
        public const string Export = "teams.export";
        public const string GetState = "teams.getState";
        public const string Import = "teams.import";
        public const string NavigateBack = "teams.navigateBack";
        public const string NavigateChat = "teams.navigateChat";
        public const string OpenTrace = "teams.openTrace";
        public const string PatchMember = "teams.patchMember";
        public const string PatchTeam = "teams.patchTeam";
        public const string Save = "teams.save";
        public const string Select = "teams.select";
        public const string SelectCapabilityTab = "teams.selectCapabilityTab";
        public const string SelectMember = "teams.selectMember";
        public const string SetCapability = "teams.setCapability";
        public const string SetEnabled = "teams.setEnabled";
    }

    public static class Editor
    {
        public const string CloseTab = "editor.closeTab";
        public const string GetState = "editor.getState";
        public const string Save = "editor.save";
        public const string SelectTab = "editor.selectTab";
        public const string SetContent = "editor.setContent";
        public const string SetViewMode = "editor.setViewMode";
    }

    /// <summary>Host → page <c>hostEvent</c> names (not RPC methods).</summary>
    public static class HostEvents
    {
        public const string ComposerFocus = "composer.focus";
        public const string DismissOverlays = "shell.dismissOverlays";
    }
}
