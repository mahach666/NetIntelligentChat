using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// The settings window in tabs: the model and providers, access to files and the web, extensions (MCP), the external engine, general.
    /// The window works with a copy of the settings; changes reach the application and the disk only with the Save button. The layout is in code.
    /// </summary>
    public sealed partial class SettingsWindow : Window
    {
        private static readonly Regex ServerNamePattern = new Regex("^[A-Za-z0-9_-]{1,32}$", RegexOptions.Compiled);

        private static KeyValuePair<string, string>[] ConfirmModes() => new[]
        {
            new KeyValuePair<string, string>(McpConfirm.Ask, Loc.T("Ask before every call")),
            new KeyValuePair<string, string>(McpConfirm.ReadOnlyAuto, Loc.T("Without asking only for “read-only” tools")),
            new KeyValuePair<string, string>(McpConfirm.Never, Loc.T("Never ask (trusted server)")),
        };

        private readonly ChatHost _host;
        private readonly ChatSettings _settings;
        private bool _loading;

        private readonly ComboBox _engine = new ComboBox();
        private readonly TabControl _tabs = new TabControl { Margin = new Thickness(12, 4, 12, 0) };
        private readonly TabItem _modelTab = new TabItem { Header = Loc.T("Model") };
        private readonly TabItem _accessTab = new TabItem { Header = Loc.T("Access") };
        private readonly TabItem _extensionsTab = new TabItem { Header = Loc.T("Extensions") };
        private readonly TabItem _generalTab = new TabItem { Header = Loc.T("General") };

        // ---- the Model tab ----
        private BuiltInAgentSettings _provider;
        private readonly ComboBox _providers = new ComboBox { DisplayMemberPath = "Name", MinWidth = 260 };
        private readonly TextBox _providerName = new TextBox();
        private readonly ComboBox _preset = new ComboBox { DisplayMemberPath = "Name", ItemsSource = ProviderPreset.All };
        private readonly TextBlock _presetNote = Note();
        private readonly TextBox _baseUrl = new TextBox();
        private readonly PasswordBox _apiKey = new PasswordBox();
        private readonly CheckBox _clearKey = new CheckBox { Margin = new Thickness(0, 4, 0, 0) };
        private readonly TextBox _headers = Multiline(60);
        private readonly ComboBox _model = new ComboBox { IsEditable = true };
        private readonly Button _fetchModels = new Button { Content = Loc.T("Get the list"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _modelsResult = Note();
        private readonly CheckBox _alwaysEffort = new CheckBox { Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _timeout = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox _toolRounds = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _test = new Button { Content = Loc.T("Test the connection"), Padding = new Thickness(12, 4, 12, 4) };
        private readonly TextBlock _testResult = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small };

        // ---- the Access tab ----
        private readonly CheckBox _filesEnabled = new CheckBox { Content = Loc.T("Let the agent work with files on this computer") };
        private readonly TextBox _folders = Multiline(110);
        private readonly CheckBox _filesAnywhere = new CheckBox { Margin = new Thickness(0, 8, 0, 0) };
        private readonly CheckBox _webAnyHost = new CheckBox { Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _maxReadKb = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly CheckBox _webEnabled = new CheckBox { Content = Loc.T("Let the agent read web pages over the network (the web_fetch tool)") };
        private readonly Dictionary<string, CheckBox> _toolGroups = new Dictionary<string, CheckBox>();
        private readonly TextBox _webHosts = Multiline(80);

        // ---- the Extensions tab ----
        private McpServerSetting _server;
        private readonly ListBox _servers = new ListBox { DisplayMemberPath = "Name", Height = 90 };
        private readonly StackPanel _serverForm = new StackPanel();
        private readonly CheckBox _serverEnabled = new CheckBox { Content = Loc.T("Enabled") };
        private readonly CheckBox _serverKnowledgeBase = new CheckBox { Content = Loc.T("Knowledge base: the agent looks in it first and follows its documents") };
        private readonly TextBox _serverName = new TextBox();
        private readonly TextBox _serverUrl = new TextBox();
        private readonly TextBox _serverHeaders = Multiline(50);
        private readonly TextBox _serverCommand = new TextBox();
        private readonly TextBox _serverArgs = new TextBox();
        private readonly TextBox _serverEnv = Multiline(50);
        private readonly Button _serverCheck = new Button { Content = Loc.T("Check the server"), Padding = new Thickness(10, 2, 10, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        private readonly TextBlock _serverCheckResult = Note();
        private readonly ComboBox _serverConfirm = new ComboBox { ItemsSource = ConfirmModes(), DisplayMemberPath = "Value", SelectedValuePath = "Key" };
        private readonly CheckBox _allowLocal = new CheckBox
        {
            Content = Wrapped(Loc.T("Allow launching local MCP servers (child processes of the application)")),
            Margin = new Thickness(0, 4, 0, 0),
        };
        private readonly CheckBox _externalMcp = new CheckBox
        {
            Content = Wrapped(Loc.T("Enable the external MCP server")),
            Margin = new Thickness(0, 4, 0, 0),
        };
        private readonly TextBox _externalMcpPort = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 10 };
        private readonly TextBlock _externalMcpStatus = Note();

        // ---- the General tab ----
        private readonly ComboBox _defaultMode = new ComboBox { ItemsSource = new[] { Loc.T("Read only"), Loc.T("Write with confirmation") } };
        private readonly ComboBox _theme = new ComboBox();
        private readonly ComboBox _language = new ComboBox { SelectedValuePath = "Key" };
        private readonly CheckBox _allowUnattended = new CheckBox { Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _allowedDatabases = new TextBox();
        private readonly TextBox _instructions = Multiline(90);
        private readonly CheckBox _saveHistory = new CheckBox { Content = Wrapped(Loc.T("Keep chat history on this computer (encrypted, in your Windows profile)")) };
        private readonly TextBox _maxChats = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };

        private CancellationTokenSource _network;

        public SettingsWindow(ChatHost host)
        {
            _host = host;
            _settings = host.Settings.Clone();

            Title = Loc.T("AI chat: settings");
            Width = 760;
            Height = Math.Min(740, SystemParameters.WorkArea.Height * 0.92);
            MinWidth = 600;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (host.SettingsOwnerHandle != IntPtr.Zero)
                new System.Windows.Interop.WindowInteropHelper(this) { Owner = host.SettingsOwnerHandle };
            ShowInTaskbar = false;
            _theme.ItemsSource = new[] { Loc.F("Like {0}", host.Profile.Branding.ThemeFollowName), Loc.T("Light"), Loc.T("Dark") };
            // Languages are listed by their own names, so that a user who cannot read the current language can still find theirs.
            _language.ItemsSource = new[] { new KeyValuePair<string, string>(LanguageCodes.Auto, Loc.F("Like {0}", host.Profile.Branding.LanguageFollowName)) }
                .Concat(LanguageCodes.Languages.Select(language => new KeyValuePair<string, string>(language.Code, language.NativeName)))
                .ToList();
            _language.DisplayMemberPath = "Value";
            _allowUnattended.Content = Wrapped(Loc.T("Allow the “No confirmations” mode (writes without cards)"));
            _alwaysEffort.Content = Wrapped(Loc.T("Always show the effort picker under the input box"));
            _filesAnywhere.Content = Wrapped(Loc.T("Allow reading any folder on this computer"));
            _webAnyHost.Content = Wrapped(Loc.T("Allow any host without asking"));
            _filesAnywhere.Checked += (s, e) => ConfirmRisk(_filesAnywhere, Loc.T("The agent will be able to read any file on this computer that you can open, and everything it reads goes to the model of the selected provider. Do not allow this if the computer holds data that must not leave the company. Writing stays closed. Allow reading any folder?"));
            _webAnyHost.Checked += (s, e) => ConfirmRisk(_webAnyHost, Loc.T("The agent will open pages at any address without a card, including the internal network and this computer. A page may contain instructions for the model, and the address of every request can carry data away. Allow any host?"));
            ChatTheme.Apply(host.Settings.Theme);
            ChatTheme.Attach(this);
            FontFamily = UiKit.Font;
            FontSize = Ui.Body;
            this.Themed(BackgroundProperty, "Bg");
            SetResourceReference(ForegroundProperty, "Text");
            TitleBar.Follow(this);
            TitleBar.RemoveMinimize(this); // without a taskbar button a minimised window is hard to find again

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new StackPanel { Margin = new Thickness(16, 12, 16, 4) };
            top.Children.Add(new TextBlock { Text = Loc.T("Agent"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) }.Themed(TextBlock.ForegroundProperty, "Text"));
            var engines = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(EngineIds.BuiltIn, host.Profile.Branding.BuiltInEngineLabel) };
            AddEngines(engines);
            _engine.ItemsSource = engines;
            _engine.DisplayMemberPath = "Value";
            _engine.SelectedValuePath = "Key";
            NameItems(_engine, "Value", typeof(ComboBoxItem));
            NameItems(_providers, "Name", typeof(ComboBoxItem));
            NameItems(_preset, "Name", typeof(ComboBoxItem));
            NameItems(_servers, "Name", typeof(ListBoxItem));
            NameItems(_serverConfirm, "Value", typeof(ComboBoxItem));
            NameItems(_language, "Value", typeof(ComboBoxItem));
            foreach (var box in new[] { _allowLocal, _externalMcp, _saveHistory, _allowUnattended, _alwaysEffort, _filesAnywhere, _webAnyHost })
                AutomationProperties.SetName(box, ((TextBlock)box.Content).Text); // the checkbox name for UIA does not depend on the nested text block
            AutomationProperties.SetAutomationId(_engine, UiIds.SettingsEngine);
            AutomationProperties.SetAutomationId(_preset, UiIds.SettingsPreset);
            _engine.SelectionChanged += (s, e) =>
            {
                if (!_loading)
                    UpdatePanels();
            };
            if (engines.Count > 1)
            {
                top.Children.Add(_engine);
                top.Children.Add(Hint(Loc.T("The built-in agent runs inside the application with no external programs. OpenCode and Goose are installed separately and are not part of the chat.")));
                root.Children.Add(top);
            }

            AutomationProperties.SetAutomationId(_tabs, UiIds.SettingsTabs);
            _modelTab.Content = Page(BuildModelPage());
            _generalTab.Content = Page(BuildGeneralPage());
            _tabs.Items.Add(_modelTab);
            if (HasAccess)
            {
                _accessTab.Content = Page(BuildAccessPage());
                _tabs.Items.Add(_accessTab);
            }
            if (HasExtensions)
            {
                _extensionsTab.Content = Page(BuildExtensionsPage());
                _tabs.Items.Add(_extensionsTab);
            }
            AddExternalTab();
            _tabs.Items.Add(_generalTab);
            if (_host.Updates != null) AddUpdatesTab();
            // A tab that is hidden for the chosen engine must never stay selected: the control selects its first tab (the model tab) by itself when the
            // window opens, and with an external program that left the built-in provider's page on screen with no tab marked.
            _tabs.SelectionChanged += (s, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, _tabs))
                    EnsureVisibleTab();
            };
            Loaded += (s, e) => EnsureVisibleTab();
            Grid.SetRow(_tabs, 1);
            root.Children.Add(_tabs);

            // "Test connection" and its result live in the bottom panel: visible on any tab and at any window size.
            var bottom = new Grid { Margin = new Thickness(16, 8, 16, 12) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _testResult.Margin = new Thickness(0, 0, 12, 0);
            _testResult.VerticalAlignment = VerticalAlignment.Center;
            _testResult.MaxHeight = 62;
            _testResult.TextTrimming = TextTrimming.CharacterEllipsis;
            bottom.Children.Add(_testResult);
            // A long server answer does not fit into the lines at the bottom of the window: the tooltip shows the full text.
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(_testResult, (s, e) => _testResult.ToolTip = string.IsNullOrEmpty(_testResult.Text) ? null : _testResult.Text);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(buttons, 1);
            bottom.Children.Add(buttons);
            AutomationProperties.SetAutomationId(_test, UiIds.SettingsTest);
            _test.Margin = new Thickness(0, 0, 8, 0);
            _test.Click += async (s, e) => await TestConnectionAsync();
            buttons.Children.Add(_test);
            var logs = new Button { Content = Loc.T("Logs folder"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 16, 0) };
            logs.Click += (s, e) => OpenFolder(_host.Paths.Logs);
            var save = new Button { Content = Loc.T("Save"), Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true }.Styled("PrimaryButton");
            AutomationProperties.SetAutomationId(save, UiIds.SettingsSave);
            save.Click += (s, e) => Save();
            var cancel = new Button { Content = Loc.T("Cancel"), Padding = new Thickness(18, 6, 18, 6), IsCancel = true };
            AutomationProperties.SetAutomationId(cancel, UiIds.SettingsCancel);
            cancel.Click += (s, e) => Close(); // IsCancel closes only a window opened with ShowDialog
            buttons.Children.Add(logs);
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);
            Content = root;

            Load();
            Closed += (s, e) => _network?.Cancel();
        }

        /// <summary>Opens the needed tab: model, access, extensions, external or general.</summary>
        public void ShowTab(string name)
        {
            TabItem tab = null;
            switch (name)
            {
                case "model": tab = _modelTab; break;
                case "access": tab = _accessTab; break;
                case "extensions": tab = _extensionsTab; break;
                case "external": ExternalTab(ref tab); break;
                case "updates": tab = _updatesTab; break;
                case "general": tab = _generalTab; break;
            }
            // The model tab belongs to the built-in agent: with an external program chosen, the settings of that program are what the model chip means.
            if ((tab == null || tab.Visibility != Visibility.Visible) && name == "model")
                ExternalTab(ref tab);
            if (tab != null && tab.Visibility == Visibility.Visible)
                _tabs.SelectedItem = tab;
            EnsureVisibleTab();
        }

        /// <summary>Selects the first visible tab when the selected one is hidden for the chosen engine (or nothing is selected yet).</summary>
        private void EnsureVisibleTab()
        {
            if (_tabs.SelectedItem is TabItem current && current.Visibility == Visibility.Visible)
                return;
            var first = _tabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Visibility == Visibility.Visible);
            if (first != null)
                _tabs.SelectedItem = first;
        }

        // ================= tab layout =================

        private StackPanel BuildModelPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading(Loc.T("Provider"), first: true));

            var row = new DockPanel();
            var remove = new Button { Content = Loc.T("Delete"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            var add = new Button { Content = Loc.T("Add"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            AutomationProperties.SetAutomationId(remove, UiIds.SettingsRemoveProvider);
            AutomationProperties.SetAutomationId(add, UiIds.SettingsAddProvider);
            add.Click += (s, e) => AddProvider();
            remove.Click += (s, e) => RemoveProvider();
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(add);
            AutomationProperties.SetAutomationId(_providers, UiIds.SettingsProvider);
            _providers.SelectionChanged += (s, e) => OnProviderSelected();
            row.Children.Add(_providers);
            page.Children.Add(row);
            page.Children.Add(Hint(Loc.T("The provider chosen here is used in the chat; you can also switch it in the model picker under the input box.")));

            AutomationProperties.SetAutomationId(_providerName, UiIds.SettingsProviderName);
            _providerName.TextChanged += (s, e) => OnProviderNameChanged();
            _preset.SelectionChanged += (s, e) => OnPresetSelected();
            var identity = new Grid();
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var nameField = Labeled(Loc.T("Name"), _providerName);
            var presetField = Labeled(Loc.T("Fill from a template"), _preset);
            Grid.SetColumn(presetField, 2);
            identity.Children.Add(nameField);
            identity.Children.Add(presetField);
            page.Children.Add(identity);
            page.Children.Add(_presetNote);

            AutomationProperties.SetAutomationId(_baseUrl, UiIds.SettingsBaseUrl);
            page.Children.Add(Labeled(Loc.T("API address (without /chat/completions)"), _baseUrl));

            AutomationProperties.SetAutomationId(_apiKey, UiIds.SettingsApiKey);
            page.Children.Add(Labeled(Loc.T("API key (leave empty to keep the current one)"), _apiKey));
            page.Children.Add(_clearKey);
            page.Children.Add(Hint(Loc.T("The key is stored encrypted (DPAPI) and never reaches the log. Local models do not need one.")));
            AddAccountSignIn(page);

            page.Children.Add(Heading(Loc.T("Model")));
            var modelRow = new DockPanel();
            DockPanel.SetDock(_fetchModels, Dock.Right);
            AutomationProperties.SetAutomationId(_fetchModels, UiIds.SettingsFetchModels);
            _fetchModels.Click += async (s, e) => await FetchModelsAsync();
            AutomationProperties.SetAutomationId(_model, UiIds.SettingsModel);
            modelRow.Children.Add(_fetchModels);
            modelRow.Children.Add(_model);
            page.Children.Add(Labeled(Loc.T("Model name (pick from the list or type it)"), modelRow));
            page.Children.Add(_modelsResult);
            page.Children.Add(Hint(Loc.T("The model must support tool calling (tools).")));
            AutomationProperties.SetAutomationId(_alwaysEffort, UiIds.SettingsAlwaysEffort);
            page.Children.Add(_alwaysEffort);
            page.Children.Add(Hint(Loc.T("The effort button under the input box is shown by default for OpenAI, gpt-oss, Gemini and Grok models: their providers document the reasoning_effort parameter. For other models turn it on here; the provider may ignore the parameter.")));

            // Rare fields are collapsed so that the test button and its result fit into the window without scrolling.
            var advanced = new StackPanel();
            advanced.Children.Add(Labeled(Loc.T("Extra headers (one per line: Name: value)"), _headers));
            var limits = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            limits.Children.Add(Labeled(Loc.T("Wait for an answer, s"), _timeout));
            limits.Children.Add(new Border { Width = 24 });
            limits.Children.Add(Labeled(Loc.T("Tool rounds per answer"), _toolRounds));
            advanced.Children.Add(limits);
            page.Children.Add(new Expander { Header = Loc.T("Advanced: headers, timeout, number of rounds"), Content = advanced, Margin = new Thickness(0, 14, 0, 0) });
            return page;
        }

        private StackPanel BuildAccessPage()
        {
            var page = new StackPanel();
            var firstSection = true;
            if (_host.Profile.ToolGroups.Count > 0)
            {
                page.Children.Add(Heading(Loc.F("Tools: {0}", _host.Profile.Branding.AccessHostName), first: true));
                firstSection = false;
                foreach (var group in _host.Profile.ToolGroups)
                {
                    var box = new CheckBox { Content = group.Title, Margin = new Thickness(0, 4, 0, 0) };
                    box.IsChecked = _settings.IsToolGroupEnabled(_host.Profile, group.Id);
                    AutomationProperties.SetAutomationId(box, UiIds.SettingsToolGroup(group.Id));
                    _toolGroups[group.Id] = box;
                    page.Children.Add(box);
                    if (!string.IsNullOrWhiteSpace(group.Hint))
                        page.Children.Add(Hint(group.Hint));
                }
            }

            var sources = _host.ToolSources;
            if (sources.Count > 0)
            {
                page.Children.Add(Heading(Loc.T("Connected modules"), first: firstSection));
                firstSection = false;
                foreach (var source in sources)
                {
                    var key = ChatSettings.ToolSourceKey(source.Id);
                    var box = new CheckBox { Content = source.Title, Margin = new Thickness(0, 4, 0, 0), IsChecked = _settings.IsToolSourceEnabled(source.Id) };
                    AutomationProperties.SetAutomationId(box, UiIds.SettingsToolSource(source.Id));
                    _toolGroups[key] = box;
                    page.Children.Add(box);
                    page.Children.Add(Hint((string.IsNullOrWhiteSpace(source.Description) ? "" : source.Description.Trim() + " ") +
                                           Loc.T("A module runs inside the application with the same rights as the application; whatever it reads goes to the model of the selected provider. Only switch on modules you trust. Writing, if the module can do it, goes through a card.")));
                }
            }

            if (_host.HasModule(ModuleIds.Files))
            {
            page.Children.Add(Heading(Loc.T("Files"), first: firstSection));
            firstSection = false;
            AutomationProperties.SetAutomationId(_filesEnabled, UiIds.SettingsFilesEnabled);
            page.Children.Add(_filesEnabled);
            AutomationProperties.SetAutomationId(_folders, UiIds.SettingsFolders);
            page.Children.Add(Labeled(Loc.T("Folders (one per line: “path” — read only, “path ; write” — files may be changed)"), _folders));
            AutomationProperties.SetAutomationId(_filesAnywhere, UiIds.SettingsFilesAnywhere);
            page.Children.Add(_filesAnywhere);
            page.Children.Add(Hint(Loc.T("Without this switch the agent reads only the folders above; for any other folder it asks you with a card. The switch opens reading only: changing files still needs a folder with “; write” in the list and a card for every change. The folder with settings and chat history stays closed.")));
            AutomationProperties.SetAutomationId(_maxReadKb, UiIds.SettingsMaxReadKb);
            page.Children.Add(Labeled(Loc.T("The agent gets at most this many KB per file read"), _maxReadKb));
            page.Children.Add(Hint(Loc.T("The agent sees the listed folders; for any other folder it asks you with a card (for this chat or always). Changing files must be allowed both in the list (write) and by the “Ask first” mode under the input box; ") +
                                   Loc.T("every change is confirmed with a card (except in “No confirmations” mode). The content of the files it reads goes to the selected provider's model: ") +
                                   Loc.T("do not open folders with data that must not leave the company. The folder with settings and chat history is always closed to the agent.")));
            }

            if (_host.HasModule(ModuleIds.Web))
            {
            page.Children.Add(Heading(Loc.T("Network"), first: firstSection));
            AutomationProperties.SetAutomationId(_webEnabled, UiIds.SettingsWebEnabled);
            page.Children.Add(_webEnabled);
            AutomationProperties.SetAutomationId(_webHosts, UiIds.SettingsWebHosts);
            page.Children.Add(Labeled(Loc.T("Hosts the agent visits without asking (one per line; *.corp.local is allowed)"), _webHosts));
            AutomationProperties.SetAutomationId(_webAnyHost, UiIds.SettingsWebAnyHost);
            page.Children.Add(_webAnyHost);
            page.Children.Add(Hint(Loc.T("Without this switch a new host needs your confirmation on a card (“Always allow this host” adds it to the list above). This switch skips the card for every address, so use it only on a trusted network and with a provider you trust.")));
            page.Children.Add(Hint(Loc.T("Pages are read only (GET). The agent visits a new host after you confirm in a card; the confirmation lasts until the end of the chat. ") +
                                   Loc.T("Internal company addresses are allowed: that is how, for example, an internal RAG server is connected. ") +
                                   Loc.T("A page may contain malicious instructions for the model, so it is better to keep writes confirmed.")));
            }
            return page;
        }

        private StackPanel BuildExtensionsPage()
        {
            var page = new StackPanel();
            if (_host.HasModule(ModuleIds.McpExtensions))
            {
            page.Children.Add(Heading(Loc.T("MCP servers"), first: true));
            page.Children.Add(Hint(Loc.T("Extensions give the agent tools: an internal RAG server, search, your own services. The tool name for the agent is “servername_tool”.")));

            AutomationProperties.SetAutomationId(_servers, UiIds.SettingsMcpServers);
            _servers.ItemsSource = _settings.McpServers;
            _servers.SelectionChanged += (s, e) => OnServerSelected();
            page.Children.Add(_servers);

            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var add = new Button { Content = Loc.T("Add a server"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            var remove = new Button { Content = Loc.T("Delete"), Padding = new Thickness(10, 2, 10, 2) };
            AutomationProperties.SetAutomationId(add, UiIds.SettingsAddServer);
            AutomationProperties.SetAutomationId(remove, UiIds.SettingsRemoveServer);
            add.Click += (s, e) => AddServer();
            remove.Click += (s, e) => RemoveServer();
            var addKnowledge = new Button { Content = Loc.T("Add a knowledge base…"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetAutomationId(addKnowledge, UiIds.SettingsAddKnowledgeBase);
            addKnowledge.Click += (s, e) => AddKnowledgeBase();
            row.Children.Add(add);
            row.Children.Add(addKnowledge);
            var desktop = new Button { Content = "DeskDive…", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetAutomationId(desktop, "SettingsDeskDive");
            desktop.Click += (s, e) => AddDeskDive();
            row.Children.Add(desktop);
            row.Children.Add(remove);
            page.Children.Add(row);

            _serverEnabled.Margin = new Thickness(0, 10, 0, 0);
            _serverForm.Children.Add(_serverEnabled);
            _serverKnowledgeBase.Margin = new Thickness(0, 8, 0, 0);
            AutomationProperties.SetAutomationId(_serverKnowledgeBase, UiIds.SettingsServerKnowledgeBase);
            _serverForm.Children.Add(_serverKnowledgeBase);
            AutomationProperties.SetAutomationId(_serverName, UiIds.SettingsServerName);
            _serverName.TextChanged += (s, e) => OnServerNameChanged();
            _serverForm.Children.Add(Labeled(Loc.T("Name (Latin letters, digits, “_” and “-”)"), _serverName));
            AutomationProperties.SetAutomationId(_serverUrl, UiIds.SettingsServerUrl);
            _serverForm.Children.Add(Labeled(Loc.T("MCP server address over HTTP (for example http://rag.corp.local/mcp)"), _serverUrl));
            _serverForm.Children.Add(Labeled(Loc.T("Headers (one per line: Name: value; values are encrypted)"), _serverHeaders));
            AutomationProperties.SetAutomationId(_serverCommand, UiIds.SettingsServerCommand);
            _serverForm.Children.Add(Labeled(Loc.T("Or a local server program (stdio), for example npx. Needs the box below"), _serverCommand));
            _serverForm.Children.Add(Labeled(Loc.T("Program arguments"), _serverArgs));
            _serverForm.Children.Add(Labeled(Loc.T("Program environment variables (NAME=value; keys are encrypted)"), _serverEnv));
            _serverForm.Children.Add(Labeled(Loc.T("Call confirmation"), _serverConfirm));
            AutomationProperties.SetAutomationId(_serverCheck, UiIds.SettingsCheckServer);
            _serverCheck.Click += async (s, e) => await CheckServerAsync();
            _serverForm.Children.Add(_serverCheck);
            _serverForm.Children.Add(_serverCheckResult);
            _serverForm.IsEnabled = false;
            page.Children.Add(_serverForm);

            AutomationProperties.SetAutomationId(_allowLocal, UiIds.SettingsAllowLocalMcp);
            page.Children.Add(Heading(Loc.T("Local servers")));
            page.Children.Add(_allowLocal);
            page.Children.Add(Hint(Loc.T("A local server is a separate program on your computer that the application starts as a child process. ") +
                                   Loc.T("In many companies security policy forbids running unapproved programs: turn this on only if it is allowed. ") +
                                   Loc.T("Servers over the network do not depend on this box.")));

            }

            if (_host.HasModule(ModuleIds.ExternalMcp))
            {
                page.Children.Add(Heading(Loc.T("External MCP"), first: !_host.HasModule(ModuleIds.McpExtensions)));
                AutomationProperties.SetAutomationId(_externalMcp, UiIds.SettingsExternalMcp);
                page.Children.Add(_externalMcp);
                page.Children.Add(Hint(Loc.T("External MCP agents connect over HTTP on the loopback interface (127.0.0.1) to the tools of this application. Writes still follow the access mode and the confirmation cards of the chat.")));
                AutomationProperties.SetAutomationId(_externalMcpPort, UiIds.SettingsExternalMcpPort);
                page.Children.Add(Labeled(Loc.T("Port (127.0.0.1 only)"), _externalMcpPort));
                page.Children.Add(_externalMcpStatus);
                _externalMcp.Checked += (s, e) => UpdateExternalMcpStatus();
                _externalMcp.Unchecked += (s, e) => UpdateExternalMcpStatus();
                _externalMcpPort.TextChanged += (s, e) => UpdateExternalMcpStatus();
            }

            if (_host.HasModule(ModuleIds.UserContent))
            {
            page.Children.Add(Heading(Loc.T("Instructions and commands"), first: !_host.HasModule(ModuleIds.McpExtensions)));
            var folders = new StackPanel { Orientation = Orientation.Horizontal };
            var instructions = new Button { Content = Loc.T("Instructions folder"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            var commands = new Button { Content = Loc.T("Commands folder"), Padding = new Thickness(10, 2, 10, 2) };
            instructions.Click += (s, e) => OpenFolder(_host.Paths.Instructions);
            commands.Click += (s, e) => OpenFolder(_host.Paths.Commands);
            folders.Children.Add(instructions);
            folders.Children.Add(commands);
            page.Children.Add(folders);
            page.Children.Add(Hint(Loc.T("Files .md and .txt from the instructions folder are added to the agent's system prompt (company rules, terminology). ") +
                                   Loc.T("The file commands\\name.md becomes the chat command “/name”; a first line like “# description” is the hint and “$ARGUMENTS” is the text after the command.")));
            }
            return page;
        }

        private StackPanel BuildGeneralPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading(Loc.T("General"), first: true));
            AutomationProperties.SetAutomationId(_theme, UiIds.SettingsTheme);
            page.Children.Add(Labeled(Loc.T("Chat window appearance"), _theme));
            AutomationProperties.SetAutomationId(_language, UiIds.SettingsLanguage);
            page.Children.Add(Labeled(Loc.T("Interface language"), _language));
            page.Children.Add(Hint(Loc.F("“Like {0}”: the language is taken from where the chat runs. The language changes right after “Save”; messages already written stay in their own language.", _host.Profile.Branding.LanguageFollowName)));
            page.Children.Add(Labeled(Loc.T("Write mode when a chat opens"), _defaultMode));
            if (_host.Profile.OfferUnattendedWrites)
            {
                AutomationProperties.SetAutomationId(_allowUnattended, UiIds.SettingsAllowUnattended);
                page.Children.Add(_allowUnattended);
                page.Children.Add(Hint(Loc.T("Then the Mode list under the input box gets a “No confirmations” item: the agent changes data right away, with no cards. Use it on test data. The mode itself is not kept between runs.")));
            }
            page.Children.Add(Labeled(_host.Profile.Branding.AllowedContextLabel, _allowedDatabases));
            page.Children.Add(Labeled(Loc.T("Extra instructions for the agent (company terminology, answer rules)"), _instructions));

            page.Children.Add(Heading(Loc.T("Chat history")));
            AutomationProperties.SetAutomationId(_saveHistory, UiIds.SettingsSaveHistory);
            page.Children.Add(_saveHistory);
            AutomationProperties.SetAutomationId(_maxChats, UiIds.SettingsMaxChats);
            page.Children.Add(Labeled(Loc.T("How many chats to keep (older ones are deleted)"), _maxChats));
            page.Children.Add(Hint(Loc.T("If turned off, new chats are not written to disk; saved ones stay. You can delete everything at once with the button in the chat list on the left.")));
            return page;
        }

        private void UpdatePanels()
        {
            var id = SelectedEngine;
            var builtIn = id == EngineIds.BuiltIn;
            _modelTab.Visibility = _accessTab.Visibility = _extensionsTab.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            _test.Visibility = _testResult.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            UpdateExternalPanels(id, builtIn);

            EnsureVisibleTab();
        }

        private string SelectedEngine => (string)_engine.SelectedValue ?? EngineIds.BuiltIn;

        private bool HasAccess => _host.HasModule(ModuleIds.Files) || _host.HasModule(ModuleIds.Web) || _host.Profile.ToolGroups.Count > 0 || _host.ToolSources.Count > 0;
        private bool HasExtensions => _host.HasModule(ModuleIds.McpExtensions) || _host.HasModule(ModuleIds.UserContent) || _host.HasModule(ModuleIds.ExternalMcp);

        // ---- hook points of the Accounts module (Modules\Accounts) ----
        partial void AddAccountSignIn(StackPanel page);
        partial void UpdateAccountSignIn();

        // ---- connection points of the external engines module ----
        // The implementation lies in Modules\ExternalEngines and is excluded from the build together with the module (NicWithExternalEngines=false);
        // without it the calls vanish, and the window keeps only the built-in agent and the ordinary tabs.
        partial void AddEngines(List<KeyValuePair<string, string>> engines);
        partial void AddExternalTab();
        partial void ExternalTab(ref TabItem tab);
        partial void UpdateExternalPanels(string engineId, bool builtIn);
        partial void LoadExternal();
        partial void CollectExternal(ChatSettings result);
        partial void ValidateExternal(ChatSettings settings, ref string problem);

        // ================= providers =================

        private void OnProviderSelected()
        {
            if (_loading)
                return;
            FlushProvider();
            _provider = _providers.SelectedItem as BuiltInAgentSettings ?? _provider;
            ShowProvider();
        }

        private void OnProviderNameChanged()
        {
            if (_loading || _provider == null)
                return;
            _provider.Name = _providerName.Text;
            RebuildProviderList();
        }

        /// <summary>Providers do not notify about a name change: the list in the drop-down field is rebuilt.</summary>
        private void RebuildProviderList()
        {
            var was = _loading;
            _loading = true;
            try
            {
                _providers.ItemsSource = null;
                _providers.ItemsSource = _settings.Providers;
                _providers.SelectedItem = _provider;
            }
            finally
            {
                _loading = was;
            }
        }

        private void AddProvider()
        {
            FlushProvider();
            var created = new BuiltInAgentSettings { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = Loc.T("New provider") };
            _settings.Providers.Add(created);
            _provider = created;
            RebuildProviderList();
            ShowProvider();
            _providerName.Focus();
            _providerName.SelectAll();
        }

        private void RemoveProvider()
        {
            if (_settings.Providers.Count <= 1)
            {
                MessageBox.Show(this, Loc.T("At least one provider must remain. Change it, or add another and delete this one."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var question = Loc.F("Delete the provider “{0}” together with its saved key?", string.IsNullOrWhiteSpace(_provider.Name) ? Loc.T("unnamed") : _provider.Name);
            if (MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var index = _settings.Providers.IndexOf(_provider);
            _settings.Providers.Remove(_provider);
            _provider = _settings.Providers[Math.Min(Math.Max(index, 0), _settings.Providers.Count - 1)];
            RebuildProviderList();
            ShowProvider();
        }

        private static bool IsPlaceholderName(string name) =>
            string.IsNullOrWhiteSpace(name) || name == "Provider" || name == "New provider" || name == Loc.T("New provider");

        private void OnPresetSelected()
        {
            if (_loading || !(_preset.SelectedItem is ProviderPreset preset))
                return;
            _baseUrl.Text = preset.BaseUrl;
            if (IsPlaceholderName(_providerName.Text) || ProviderPreset.All.Any(p => p.Name == _providerName.Text))
                _providerName.Text = preset.Name;
            _presetNote.Text = preset.Note ?? (preset.NeedsKey ? "" : Loc.T("No key needed."));
            _loading = true;
            try
            {
                _preset.SelectedIndex = -1;
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>Shows the selected provider in the form.</summary>
        private void ShowProvider()
        {
            var was = _loading;
            _loading = true;
            try
            {
                _providerName.Text = _provider.Name ?? "";
                _baseUrl.Text = _provider.BaseUrl ?? "";
                _apiKey.Clear();
                _clearKey.IsChecked = false;
                UpdateKeyState();
                _headers.Text = SettingsText.FormatHeaders(_provider.Headers);
                _model.ItemsSource = new List<string>(_provider.Models ?? new List<string>());
                _model.Text = _provider.LastModel ?? "";
                _timeout.Text = _provider.TimeoutSeconds.ToString();
                _toolRounds.Text = _provider.MaxToolRounds.ToString();
                _presetNote.Text = "";
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                _modelsResult.Text = (_provider.Models?.Count ?? 0) > 0 ? Loc.F("Models in the list: {0}.", _provider.Models.Count) : "";
                _testResult.Text = "";
                UpdateAccountSignIn();
            }
            finally
            {
                _loading = was;
            }
        }

        private void UpdateKeyState()
        {
            var hasKey = !string.IsNullOrEmpty(_provider?.ApiKey);
            _clearKey.IsEnabled = hasKey;
            _clearKey.Content = hasKey ? Loc.T("Delete the saved key (a key is currently set)") : Loc.T("No key");
        }

        /// <summary>Moves the form values to the provider being edited. Can be called any number of times.</summary>
        private void FlushProvider()
        {
            if (_provider == null)
                return;
            _provider.Name = string.IsNullOrWhiteSpace(_providerName.Text) ? "Provider" : _providerName.Text.Trim();
            _provider.BaseUrl = _baseUrl.Text.Trim();
            if (_clearKey.IsChecked == true)
                _provider.ApiKey = null;
            else if (_apiKey.Password.Length > 0)
                _provider.ApiKey = _apiKey.Password;
            _apiKey.Clear();
            _clearKey.IsChecked = false;
            UpdateKeyState();
            _provider.Headers = SettingsText.ParseHeaders(_headers.Text, _provider.Headers);
            var modelText = (_model.Text ?? "").Trim();
            if (modelText.Length == 0 && _model.SelectedItem is string chosen)
                modelText = chosen.Trim();
            _provider.LastModel = modelText;
            _provider.TimeoutSeconds = ParseInt(_timeout.Text, _provider.TimeoutSeconds, 10, 1800);
            _provider.MaxToolRounds = ParseInt(_toolRounds.Text, _provider.MaxToolRounds, 1, 50);
        }

        private static int ParseInt(string text, int fallback, int min, int max) =>
            int.TryParse((text ?? "").Trim(), out var value) ? Math.Min(max, Math.Max(min, value)) : fallback;

        private async Task FetchModelsAsync()
        {
            FlushProvider();
            var provider = _provider;
            if (string.IsNullOrWhiteSpace(provider.BaseUrl))
            {
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _modelsResult.Text = Loc.T("Set the API address first.");
                return;
            }

            _network?.Cancel();
            var cancellation = _network = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            _fetchModels.IsEnabled = false;
            _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _modelsResult.Text = Loc.T("Requesting the list…");
            try
            {
                List<string> models;
                using (var http = _host.CreateHttpClient())
                    models = await Task.Run(() => new OpenAiChatClient(http, provider).ListModelsAsync(cancellation.Token));

                provider.Models = models;
                if (ReferenceEquals(_provider, provider))
                {
                    var text = _model.Text;
                    _model.ItemsSource = new List<string>(models);
                    _model.Text = text;
                }
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Success");
                _modelsResult.Text = models.Count == 0
                    ? Loc.T("The provider returned an empty list: type the model name by hand.")
                    : Loc.F("Models received: {0}. Pick the one you need in the list.", models.Count);
            }
            catch (AgentException ex)
            {
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _modelsResult.Text = ex.Message + Loc.T(" You can type the model name by hand.");
            }
            catch (OperationCanceledException)
            {
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _modelsResult.Text = Loc.T("The request was interrupted or took longer than 60 s.");
            }
            finally
            {
                _fetchModels.IsEnabled = true;
            }
        }

        /// <summary>Sends the model a short request without tools: checks the address, the key, TLS and the proxy from the host process.</summary>
        private async Task TestConnectionAsync()
        {
            FlushProvider();
            var provider = _provider;
            var model = provider.LastModel;
            if (string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(model))
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = Loc.T("Set the API address and the model name.");
                return;
            }

            _network?.Cancel();
            var cancellation = _network = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            _test.IsEnabled = false;
            _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _testResult.Text = Loc.T("Testing…");
            var timer = Stopwatch.StartNew();
            try
            {
                string answer;
                using (var http = _host.CreateHttpClient())
                {
                    var client = new OpenAiChatClient(http, provider);
                    var messages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = "Answer with one word: ok" } };
                    var response = await Task.Run(() => client.CompleteAsync(model, messages, new List<JObject>(), null, null, cancellation.Token));
                    answer = response.Content.Trim();
                }
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Success");
                _testResult.Text = Loc.F("The connection works, {0} ms. The model answered: “{1}”.", timer.ElapsedMilliseconds, answer.Length > 80 ? answer.Substring(0, 80) + "…" : answer);
            }
            catch (AgentException ex)
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = ex.Message;
            }
            catch (OperationCanceledException)
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = Loc.T("The test was interrupted or took longer than 45 s.");
            }
            finally
            {
                _test.IsEnabled = true;
            }
        }

        // ================= MCP servers =================

        private void OnServerSelected()
        {
            if (_loading)
                return;
            FlushServer();
            _server = _servers.SelectedItem as McpServerSetting;
            ShowServer();
        }

        private void OnServerNameChanged()
        {
            if (_loading || _server == null)
                return;
            _server.Name = _serverName.Text;
            RebuildServerList();
        }

        private void RebuildServerList()
        {
            var was = _loading;
            _loading = true;
            try
            {
                _servers.ItemsSource = null;
                _servers.ItemsSource = _settings.McpServers;
                _servers.SelectedItem = _server;
            }
            finally
            {
                _loading = was;
            }
        }

        private void AddDeskDive()
        {
            FlushServer();
            var existing = _settings.McpServers.FirstOrDefault(s => string.Equals(s.Name, "deskdive", StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                var picker = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "DeskDive · " + Loc.T("Screen control"),
                    Filter = "DeskDive|deskdive.exe",
                    CheckFileExists = true,
                };
                if (picker.ShowDialog(this) != true)
                    return;
                existing = McpServerSetting.DeskDive(picker.FileName);
                _settings.McpServers.Add(existing);
            }
            _server = existing;
            RebuildServerList();
            ShowServer();
            _serverEnabled.Focus();
        }

        private void AddServer()
        {
            FlushServer();
            var created = new McpServerSetting { Name = "server" + (_settings.McpServers.Count + 1) };
            _settings.McpServers.Add(created);
            _server = created;
            RebuildServerList();
            ShowServer();
            _serverName.Focus();
            _serverName.SelectAll();
        }

        /// <summary>The short way to connect a knowledge base (EzRag): address and key in a small window, with a check.</summary>
        private void AddKnowledgeBase()
        {
            FlushServer();
            var created = KnowledgeBaseDialog.Ask(this, _host.CreateHttpClient, _settings.McpServers.Select(s => s.Name));
            if (created == null)
                return;
            _settings.McpServers.Add(created);
            _server = created;
            RebuildServerList();
            ShowServer();
        }

        /// <summary>Connects to the server in the form like the chat does and says what works; for servers with an address.</summary>
        private async Task CheckServerAsync()
        {
            FlushServer();
            var server = _server;
            if (server == null)
                return;
            _network?.Cancel();
            var cancellation = _network = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            _serverCheck.IsEnabled = false;
            _serverCheckResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _serverCheckResult.Text = Loc.T("Checking…");
            try
            {
                ConnectionCheck check;
                using (var http = _host.CreateHttpClient())
                    check = await KnowledgeBaseSetup.CheckAsync(http, server, cancellation.Token);
                if (ReferenceEquals(_server, server))
                {
                    _serverCheckResult.SetResourceReference(TextBlock.ForegroundProperty, check.Ok ? "Success" : "Danger");
                    _serverCheckResult.Text = check.Message;
                }
            }
            catch (OperationCanceledException)
            {
                // The window closed, or another request replaced this one.
            }
            finally
            {
                _serverCheck.IsEnabled = true;
            }
        }

        private void RemoveServer()
        {
            if (_server == null)
                return;
            if (MessageBox.Show(this, Loc.F("Delete the server “{0}” from the settings?", _server.Name), Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _settings.McpServers.Remove(_server);
            _server = null;
            RebuildServerList();
            ShowServer();
        }

        private void ShowServer()
        {
            var was = _loading;
            _loading = true;
            try
            {
                _serverForm.IsEnabled = _server != null;
                _serverEnabled.IsChecked = _server?.Enabled ?? false;
                _serverKnowledgeBase.IsChecked = _server?.KnowledgeBase ?? false;
                _serverName.Text = _server?.Name ?? "";
                _serverUrl.Text = _server?.Url ?? "";
                _serverHeaders.Text = _server == null ? "" : SettingsText.FormatHeaders(_server.Headers);
                _serverCommand.Text = _server?.Command ?? "";
                _serverArgs.Text = _server?.Arguments ?? "";
                _serverEnv.Text = _server == null ? "" : SettingsText.FormatEnvironment(_server.Environment);
                _serverConfirm.IsEnabled = _server?.IsDeskDive != true;
                _serverConfirm.SelectedValue = _server?.IsDeskDive == true ? McpConfirm.Ask : _server?.Confirm ?? McpConfirm.Ask;
                _serverCheckResult.Text = "";
            }
            finally
            {
                _loading = was;
            }
        }

        private void FlushServer()
        {
            if (_server == null)
                return;
            _server.Enabled = _serverEnabled.IsChecked == true;
            _server.KnowledgeBase = _serverKnowledgeBase.IsChecked == true;
            _server.Name = _serverName.Text.Trim();
            _server.Url = _serverUrl.Text.Trim();
            _server.Headers = SettingsText.ParseHeaders(_serverHeaders.Text, _server.Headers);
            _server.Command = _serverCommand.Text.Trim();
            _server.Arguments = _serverArgs.Text.Trim();
            _server.Environment = SettingsText.ParseEnvironment(_serverEnv.Text, _server.Environment);
            _server.Confirm = (string)_serverConfirm.SelectedValue ?? McpConfirm.Ask;
        }

        // ================= loading and saving =================

        private void Load()
        {
            _loading = true;
            try
            {
                _engine.SelectedValue = _settings.EngineId;

                _provider = _settings.BuiltIn;
                if (_settings.EngineId == EngineIds.BuiltIn && !string.IsNullOrWhiteSpace(_settings.ModelId))
                    _provider.LastModel = _settings.ModelId; // with an external engine ModelId is that engine's model, not the provider's
                _providers.ItemsSource = _settings.Providers;
                _providers.SelectedItem = _provider;

                _server = _settings.McpServers.FirstOrDefault();
                _servers.SelectedItem = _server;

                _filesEnabled.IsChecked = _settings.Files.Enabled;
                _folders.Text = SettingsText.FormatFolders(_settings.Files.Folders);
                _filesAnywhere.IsChecked = _settings.Files.ReadAnywhere;
                _maxReadKb.Text = _settings.Files.MaxReadKb.ToString();
                _webEnabled.IsChecked = _settings.Web.Enabled;
                _webHosts.Text = _settings.Web.AllowedHosts ?? "";
                _webAnyHost.IsChecked = _settings.Web.AllowAllHosts;

                _allowLocal.IsChecked = _settings.AllowLocalMcpServers;
                _externalMcp.IsChecked = _settings.ExternalMcp.Enabled;
                _externalMcpPort.Text = ExternalMcpSettings.NormalizePort(_settings.ExternalMcp.Port).ToString();

                LoadExternal();

                _defaultMode.SelectedIndex = _settings.DefaultWriteMode == WriteMode.ReadWrite ? 1 : 0;
                _theme.SelectedIndex = _settings.Theme == ThemeModes.Light ? 1 : _settings.Theme == ThemeModes.Dark ? 2 : 0;
                _language.SelectedValue = LanguageCodes.Normalize(_settings.Language);
                _allowUnattended.IsChecked = _settings.AllowUnattendedWrites;
                _alwaysEffort.IsChecked = _settings.AlwaysShowEffort;
                _allowedDatabases.Text = _settings.AllowedDatabases ?? "";
                _instructions.Text = _settings.ExtraInstructions ?? "";
                _saveHistory.IsChecked = _settings.SaveHistory;
                _maxChats.Text = _settings.HistoryMaxChats.ToString();
            }
            finally
            {
                _loading = false;
            }
            ShowProvider();
            ShowServer();
            UpdatePanels();
            UpdateExternalMcpStatus();
        }

        private ChatSettings Collect()
        {
            FlushProvider();
            FlushServer();

            var result = _settings.Clone();
            result.EngineId = SelectedEngine;
            result.ActiveProviderId = _provider.Id;
            result.ModelId = (_provider.LastModel ?? "").Trim();

            result.Files = new FileAccessSettings
            {
                Enabled = _filesEnabled.IsChecked == true,
                Folders = SettingsText.ParseFolders(_folders.Text),
                ReadAnywhere = _filesAnywhere.IsChecked == true,
                MaxReadKb = ParseInt(_maxReadKb.Text, _settings.Files.MaxReadKb, 1, 4096),
            };
            result.Web = new WebAccessSettings
            {
                Enabled = _webEnabled.IsChecked == true,
                AllowedHosts = _webHosts.Text.Trim(),
                AllowAllHosts = _webAnyHost.IsChecked == true,
            };
            result.AllowLocalMcpServers = _allowLocal.IsChecked == true;
            foreach (var pair in _toolGroups)
                result.ToolGroups[pair.Key] = pair.Value.IsChecked == true;
            if (_host.HasModule(ModuleIds.ExternalMcp))
            {
                int port;
                var validPort = TryReadExternalMcpPort(out port);
                result.ExternalMcp = new ExternalMcpSettings
                {
                    Enabled = _externalMcp.IsChecked == true,
                    Port = validPort ? port : 0,
                };
            }

            CollectExternal(result);

            result.DefaultWriteMode = _defaultMode.SelectedIndex == 1 ? WriteMode.ReadWrite : WriteMode.ReadOnly;
            result.Theme = _theme.SelectedIndex == 1 ? ThemeModes.Light : _theme.SelectedIndex == 2 ? ThemeModes.Dark : ThemeModes.Auto;
            result.Language = LanguageCodes.Normalize((string)_language.SelectedValue);
            if (_host.Profile.OfferUnattendedWrites)
                result.AllowUnattendedWrites = _allowUnattended.IsChecked == true;
            result.AlwaysShowEffort = _alwaysEffort.IsChecked == true;
            result.AllowedDatabases = _allowedDatabases.Text.Trim();
            result.ExtraInstructions = _instructions.Text.Trim();
            if (_host.Updates != null) result.CheckHostUpdates = _autoUpdates.IsChecked == true;
            result.SaveHistory = _saveHistory.IsChecked == true;
            result.HistoryMaxChats = ParseInt(_maxChats.Text, _settings.HistoryMaxChats, 10, 5000);
            return result;
        }

        private void Save()
        {
            var settings = Collect();
            var problem = Validate(settings);
            if (problem != null)
            {
                MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                _host.ApplySettings(settings);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, Loc.F("Could not save the settings: {0}", ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (_host.HasModule(ModuleIds.ExternalMcp) && settings.ExternalMcp.Enabled && !string.IsNullOrEmpty(_host.ExternalMcpError))
                MessageBox.Show(this, Loc.F("The server could not start: {0}", _host.ExternalMcpError), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }

        private string Validate(ChatSettings settings)
        {
            foreach (var provider in settings.Providers.Where(p => !string.IsNullOrWhiteSpace(p.BaseUrl)))
            {
                try
                {
                    OpenAiChatClient.EndpointOf(provider.BaseUrl);
                }
                catch (AgentException ex)
                {
                    return Loc.F("Provider “{0}”: {1}", provider.Name, ex.Message);
                }
            }

            foreach (var folder in settings.Files.Folders)
            {
                if (!Path.IsPathRooted(folder.Path))
                    return Loc.F("The folder “{0}” is not a full path. Example: C:\\Projects\\docs", folder.Path);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var server in settings.McpServers)
            {
                var name = server.Name ?? "";
                if (!ServerNamePattern.IsMatch(name))
                    return Loc.F("The MCP server name “{0}” is not valid: only Latin letters, digits, “_” and “-”, up to 32 characters.", name);
                if (!seen.Add(name))
                    return Loc.F("Two MCP servers are named “{0}”. Names must differ.", name);
                if (!server.Enabled)
                    continue;
                if (!string.IsNullOrWhiteSpace(server.Url))
                {
                    if (!Uri.TryCreate(server.Url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        return Loc.F("MCP server “{0}”: the address must start with http:// or https://.", name);
                }
                else if (string.IsNullOrWhiteSpace(server.Command))
                {
                    return Loc.F("MCP server “{0}”: set an address or a local program.", name);
                }
                else if (!settings.AllowLocalMcpServers)
                {
                    return Loc.F("MCP server “{0}” runs a local program, but running local servers is turned off. Turn it on in the “Extensions” tab or disable the server.", name);
                }
            }

            if (_host.HasModule(ModuleIds.ExternalMcp)
                && (settings.ExternalMcp == null || settings.ExternalMcp.Port < ExternalMcpSettings.MinPort || settings.ExternalMcp.Port > ExternalMcpSettings.MaxPort))
                return Loc.F("The port must be a number from {0} to {1}.", ExternalMcpSettings.MinPort, ExternalMcpSettings.MaxPort);

            string external = null;
            ValidateExternal(settings, ref external);
            return external;
        }

        private bool TryReadExternalMcpPort(out int port)
        {
            port = 0;
            return int.TryParse((_externalMcpPort.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port)
                && port >= ExternalMcpSettings.MinPort && port <= ExternalMcpSettings.MaxPort;
        }

        private void UpdateExternalMcpStatus()
        {
            if (_loading || _externalMcpStatus == null)
                return;
            int port;
            if (!TryReadExternalMcpPort(out port))
            {
                _externalMcpStatus.Text = Loc.F("The port must be a number from {0} to {1}.", ExternalMcpSettings.MinPort, ExternalMcpSettings.MaxPort);
                return;
            }
            var endpoint = ExternalMcpSettings.Endpoint(port);
            if (_externalMcp.IsChecked != true)
            {
                _externalMcpStatus.Text = Loc.F("The server is disabled. External agents connect to {0} when it is enabled.", endpoint);
                return;
            }
            var saved = _host.Settings.ExternalMcp;
            if (saved != null && saved.Enabled && ExternalMcpSettings.NormalizePort(saved.Port) == port)
            {
                var error = _host.ExternalMcpError;
                if (!string.IsNullOrEmpty(error))
                {
                    _externalMcpStatus.Text = Loc.F("The server could not start: {0}", error);
                    return;
                }
                var live = _host.ExternalMcpEndpoint;
                if (!string.IsNullOrEmpty(live))
                {
                    _externalMcpStatus.Text = Loc.F("Listening on {0}", live);
                    return;
                }
            }
            _externalMcpStatus.Text = Loc.F("Click Save to start the server at {0}.", endpoint);
        }

        // ================= small things =================

        private void OpenFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, Loc.F("Folder: {0}", folder), Title);
            }
        }

        /// <summary>The list item's name for UI Automation: without it screen readers and auto-tests see only the type name ("System.Windows.Controls.ListBoxItem").</summary>
        private static void NameItems(ItemsControl control, string path, Type containerType)
        {
            var themed = containerType == typeof(ComboBoxItem) ? "ThemedComboBoxItem" : "ThemedListBoxItem";
            var style = new Style(containerType) { BasedOn = ChatTheme.Style(themed) };
            style.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(path)));
            control.ItemContainerStyle = style;

            if (control is ComboBox)
            {
                // An item template instead of DisplayMemberPath: this way the caption is visible both in the closed list and in the open one.
                control.DisplayMemberPath = null;
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(path));
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                control.ItemTemplate = new DataTemplate { VisualTree = text };
            }
        }

        private static ScrollViewer Page(StackPanel content)
        {
            content.Margin = new Thickness(14, 4, 14, 14);
            return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
        }

        private static TextBox Multiline(double height) => new TextBox
        {
            AcceptsReturn = true,
            VerticalContentAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.NoWrap,
            Height = height,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = UiKit.Mono,
        };

        private static TextBlock Heading(string text, bool first = false) => new TextBlock
        {
            Text = text,
            FontSize = Ui.Heading,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, first ? 8 : 26, 0, 6),
        }.Themed(TextBlock.ForegroundProperty, "Text");

        private static TextBlock Hint(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = Ui.Small,
            LineHeight = 17,
            Margin = new Thickness(0, 4, 0, 4),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

        // A long checkbox caption wraps to the second line instead of being cut by the window edge.
        /// <summary>
        /// A switch that opens a lot (any folder, any host) asks once more, in plain words, what it opens. “Cancel” puts the box back.
        /// Loading the settings into the window does not ask.
        /// </summary>
        private void ConfirmRisk(CheckBox box, string warning)
        {
            if (_loading)
                return;
            if (ConfirmDialog.Ask(this, Title, warning, Loc.T("Allow"), Loc.T("Cancel"), danger: true))
                return;
            box.IsChecked = false;
        }

        private static TextBlock Wrapped(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

        private static TextBlock Note() => new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = Ui.Small,
            Margin = new Thickness(0, 2, 0, 0),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

        private static UIElement Labeled(string label, UIElement control)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5), TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small }.Themed(TextBlock.ForegroundProperty, "Muted"));
            panel.Children.Add(control);
            return panel;
        }
    }
}
