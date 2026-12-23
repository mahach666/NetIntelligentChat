namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// UI Automation identifiers: auto-tests find the chat window's elements by them (for example, <c>click id=PilotChatSend</c>).
    /// The prefix is set by the host application (<see cref="NetIntelligentChat.Core.Host.ChatProfile.AutomationPrefix"/>): so in Pilot
    /// the identifiers stay "PilotChat…", and another application has its own. Changing the names breaks tests, so they are in one place.
    /// </summary>
    public static class UiIds
    {
        /// <summary>The prefix of all identifiers. Set once when the host is created, before any window opens.</summary>
        public static string Prefix { get; set; } = "NetChat";

        public static string MenuOpen => Prefix + "Open";
        public static string Input => Prefix + "Input";
        public static string Send => Prefix + "Send";
        public static string Stop => Prefix + "Stop";
        public static string NewChat => Prefix + "New";
        public static string Settings => Prefix + "Settings";
        public static string Mode => Prefix + "Mode";
        public static string Transcript => Prefix + "Transcript";
        public static string Status => Prefix + "Status";
        public static string Approve => Prefix + "Approve";
        public static string Reject => Prefix + "Reject";
        public static string ApproveAlways => Prefix + "ApproveAlways";
        public static string ColorSwatch => Prefix + "ColorSwatch";
        public static string PermissionPrefix => Prefix + "Permission";
        public static string AssistantMessage => Prefix + "Assistant";
        public static string UserMessage => Prefix + "User";
        public static string ErrorMessage => Prefix + "Error";
        public static string Sidebar => Prefix + "Sidebar";
        public static string ShowSettings => Prefix + "ShowSettings";
        public static string ChatList => Prefix + "List";
        /// <summary>A provider or an agent program in the left column of the model window.</summary>
        public static string Provider => Prefix + "Provider";

        /// <summary>The button of the model window: who answers, the model and the reasoning effort.</summary>
        public static string Model => Prefix + "Model";
        public static string ModelSearch => Prefix + "ModelSearch";
        public static string ModelItem => Prefix + "ModelItem";
        public static string RefreshModels => Prefix + "RefreshModels";
        public static string ModeRead => Prefix + "ModeRead";
        public static string ModeWrite => Prefix + "ModeWrite";
        public static string ModeAuto => Prefix + "ModeAuto";
        /// <summary>The reasoning effort in the model window: "…Effort" is "auto", a level adds its id ("…Efforthigh").</summary>
        public static string Effort => Prefix + "Effort";

        /// <summary>An external engine has no model button of its own any more: the same as <see cref="Model"/>.</summary>
        public static string EngineModel => Model;
        public static string EngineLimits => Prefix + "EngineLimits";
        public static string Access => Prefix + "Access";
        public static string ThemeToggle => Prefix + "Theme";
        public static string ChatSearch => Prefix + "Search";
        public static string ChatTitle => Prefix + "Title";
        public static string Suggestion => Prefix + "Suggestion";

        /// <summary>The button of an installed agent program on the first screen: "…UseEngine" + the engine id.</summary>
        public static string UseEngine(string id) => Prefix + "UseEngine" + id;
        public static string SettingsTheme => Prefix + "SettingsTheme";
        public static string SettingsLanguage => Prefix + "SettingsLanguage";
        public static string SettingsAllowUnattended => Prefix + "SettingsAllowUnattended";
        public static string SettingsAlwaysEffort => Prefix + "SettingsAlwaysEffort";
        public static string CopyAnswer => Prefix + "Copy";
        public static string SettingsTabs => Prefix + "SettingsTabs";
        public static string SettingsProvider => Prefix + "SettingsProvider";
        public static string SettingsPreset => Prefix + "SettingsPreset";

        /// <summary>The checkbox of an application tool group: "…SettingsToolGroup" + the group id.</summary>
        public static string SettingsToolGroup(string id) => Prefix + "SettingsToolGroup" + id;

        /// <summary>The checkbox of a plugged-in application module (a tool source): "…SettingsToolSource" + the source id.</summary>
        public static string SettingsToolSource(string id) => Prefix + "SettingsToolSource" + id;
        public static string SettingsFilesEnabled => Prefix + "SettingsFilesEnabled";
        public static string SettingsFolders => Prefix + "SettingsFolders";
        public static string SettingsFilesAnywhere => Prefix + "SettingsFilesAnywhere";
        public static string SettingsWebEnabled => Prefix + "SettingsWebEnabled";
        public static string SettingsWebAnyHost => Prefix + "SettingsWebAnyHost";
        public static string SettingsWebHosts => Prefix + "SettingsWebHosts";
        public static string SettingsMcpServers => Prefix + "SettingsMcpServers";
        public static string SettingsExternalMcp => Prefix + "SettingsExternalMcp";
        public static string SettingsExternalMcpPort => Prefix + "SettingsExternalMcpPort";
        public static string SettingsProviderName => Prefix + "SettingsProviderName";
        public static string SettingsAddProvider => Prefix + "SettingsAddProvider";
        public static string SettingsRemoveProvider => Prefix + "SettingsRemoveProvider";
        public static string SettingsFetchModels => Prefix + "SettingsFetchModels";
        public static string SettingsMaxReadKb => Prefix + "SettingsMaxReadKb";
        public static string SettingsAddServer => Prefix + "SettingsAddServer";
        public static string SettingsRemoveServer => Prefix + "SettingsRemoveServer";
        public static string SettingsServerName => Prefix + "SettingsServerName";
        public static string SettingsServerUrl => Prefix + "SettingsServerUrl";
        public static string SettingsServerCommand => Prefix + "SettingsServerCommand";
        public static string SettingsAddKnowledgeBase => Prefix + "SettingsAddKnowledgeBase";
        public static string SettingsCheckServer => Prefix + "SettingsCheckServer";
        public static string SettingsServerKnowledgeBase => Prefix + "SettingsServerKnowledgeBase";
        public static string KnowledgeBaseAddress => Prefix + "KnowledgeBaseAddress";
        public static string KnowledgeBaseKey => Prefix + "KnowledgeBaseKey";
        public static string KnowledgeBaseCheck => Prefix + "KnowledgeBaseCheck";
        public static string KnowledgeBaseAdd => Prefix + "KnowledgeBaseAdd";
        public static string KnowledgeBaseResult => Prefix + "KnowledgeBaseResult";
        public static string SettingsAllowLocalMcp => Prefix + "SettingsAllowLocalMcp";
        public static string SettingsSaveHistory => Prefix + "SettingsSaveHistory";
        public static string SettingsMaxChats => Prefix + "SettingsMaxChats";
        public static string SettingsEngine => Prefix + "SettingsEngine";
        public static string SettingsBaseUrl => Prefix + "SettingsBaseUrl";
        public static string SettingsModel => Prefix + "SettingsModel";
        public static string SettingsApiKey => Prefix + "SettingsApiKey";
        public static string SettingsTest => Prefix + "SettingsTest";
        public static string SettingsSignIn => Prefix + "SettingsSignIn";
        public static string SettingsSignInLink => Prefix + "SettingsSignInLink";
        public static string SettingsEngineCheck => Prefix + "SettingsEngineCheck";
        public static string SettingsEngineSignIn => Prefix + "SettingsEngineSignIn";
        public static string SettingsEngineInstall => Prefix + "SettingsEngineInstall";
        public static string SettingsAllowRunners => Prefix + "SettingsAllowRunners";
        public static string SettingsEngineModels => Prefix + "SettingsEngineModels";
        public static string SettingsSave => Prefix + "SettingsSave";
        public static string SettingsCancel => Prefix + "SettingsCancel";
    }
}
