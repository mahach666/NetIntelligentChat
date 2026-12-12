namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Идентификаторы UI Automation: по ним окно чата находят автотесты (например, <c>click id=PilotChatSend</c>).
    /// Префикс задаёт приложение-хозяин (<see cref="NetIntelligentChat.Core.Host.ChatProfile.AutomationPrefix"/>): так у Pilot
    /// идентификаторы остаются «PilotChat…», а у другого приложения свои. Менять имена значит ломать тесты, поэтому они в одном месте.
    /// </summary>
    public static class UiIds
    {
        /// <summary>Префикс всех идентификаторов. Задаётся один раз при создании хозяина, до открытия окон.</summary>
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
        public static string PermissionPrefix => Prefix + "Permission";
        public static string AssistantMessage => Prefix + "Assistant";
        public static string UserMessage => Prefix + "User";
        public static string ErrorMessage => Prefix + "Error";
        public static string Sidebar => Prefix + "Sidebar";
        public static string ChatList => Prefix + "List";
        public static string Provider => Prefix + "Provider";
        public static string Model => Prefix + "Model";
        public static string ModelSearch => Prefix + "ModelSearch";
        public static string ModelItem => Prefix + "ModelItem";
        public static string RefreshModels => Prefix + "RefreshModels";
        public static string ModeRead => Prefix + "ModeRead";
        public static string ModeWrite => Prefix + "ModeWrite";
        public static string ModeAuto => Prefix + "ModeAuto";
        public static string Effort => Prefix + "Effort";
        public static string Access => Prefix + "Access";
        public static string ThemeToggle => Prefix + "Theme";
        public static string ChatSearch => Prefix + "Search";
        public static string ChatTitle => Prefix + "Title";
        public static string Suggestion => Prefix + "Suggestion";
        public static string SettingsTheme => Prefix + "SettingsTheme";
        public static string SettingsLanguage => Prefix + "SettingsLanguage";
        public static string SettingsAllowUnattended => Prefix + "SettingsAllowUnattended";
        public static string SettingsAlwaysEffort => Prefix + "SettingsAlwaysEffort";
        public static string CopyAnswer => Prefix + "Copy";
        public static string SettingsTabs => Prefix + "SettingsTabs";
        public static string SettingsProvider => Prefix + "SettingsProvider";
        public static string SettingsPreset => Prefix + "SettingsPreset";

        /// <summary>Флажок группы инструментов приложения: «…SettingsToolGroup» + идентификатор группы.</summary>
        public static string SettingsToolGroup(string id) => Prefix + "SettingsToolGroup" + id;

        /// <summary>Флажок подключённого модуля приложения (источника инструментов): «…SettingsToolSource» + идентификатор источника.</summary>
        public static string SettingsToolSource(string id) => Prefix + "SettingsToolSource" + id;
        public static string SettingsFilesEnabled => Prefix + "SettingsFilesEnabled";
        public static string SettingsFolders => Prefix + "SettingsFolders";
        public static string SettingsWebEnabled => Prefix + "SettingsWebEnabled";
        public static string SettingsWebHosts => Prefix + "SettingsWebHosts";
        public static string SettingsMcpServers => Prefix + "SettingsMcpServers";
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
        public static string SettingsAllowRunners => Prefix + "SettingsAllowRunners";
        public static string SettingsEngineModels => Prefix + "SettingsEngineModels";
        public static string SettingsSave => Prefix + "SettingsSave";
        public static string SettingsCancel => Prefix + "SettingsCancel";
    }
}
