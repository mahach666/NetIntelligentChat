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
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Modules;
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

        /// <summary>The one left and right edge of the window: the agent, the tab captions, the pages and the buttons stand on it.</summary>
        private const double Edge = 24;
        private const double TabPadding = 14; // the inner margin of a tab caption in Theme.xaml

        private readonly ChatHost _host;
        private readonly ChatSettings _settings;
        private bool _loading;

        private readonly ComboBox _engine = new ComboBox();
        private readonly TabControl _tabs = new TabControl { Margin = new Thickness(Edge - TabPadding, 4, Edge - TabPadding, 0) };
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
        private readonly TextBlock _apiKeyLabel = Label("");
        private readonly CheckBox _clearKey = new CheckBox { Content = Wrapped(Loc.T("Delete the saved key (a key is currently set)")), Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _headers = Multiline(60);
        private readonly ComboBox _model = new ComboBox { IsEditable = true };
        private readonly Button _fetchModels = new Button { Content = Loc.T("Get the list"), Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _modelsResult = Note();
        private readonly CheckBox _alwaysEffort = new CheckBox { Margin = new Thickness(0, 14, 0, 0) };
        private readonly TextBox _timeout = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox _toolRounds = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _test = new Button { Content = Loc.T("Test the connection") };
        private readonly TextBlock _testResult = Note();

        // ---- the Access tab ----
        private readonly CheckBox _filesEnabled = new CheckBox { Content = Wrapped(Loc.T("Let the agent work with files on this computer")), Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _folders = Multiline(80);
        private readonly CheckBox _filesAnywhere = new CheckBox { Margin = new Thickness(0, 14, 0, 0) };
        private readonly CheckBox _webAnyHost = new CheckBox { Margin = new Thickness(0, 14, 0, 0) };
        private readonly TextBox _maxReadKb = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly CheckBox _webEnabled = new CheckBox { Content = Wrapped(Loc.T("Let the agent read web pages over the network (the web_fetch tool)")), Margin = new Thickness(0, 8, 0, 0) };
        private readonly Dictionary<string, CheckBox> _toolGroups = new Dictionary<string, CheckBox>();
        private readonly Dictionary<ChatToolSourceEntry, CheckBox> _toolSources = new Dictionary<ChatToolSourceEntry, CheckBox>();
        private readonly TextBox _webHosts = Multiline(80);

        // ---- the Extensions tab ----
        private McpServerSetting _server;
        private readonly ListBox _servers = new ListBox { DisplayMemberPath = "Name", MaxHeight = 150 };
        private readonly TextBlock _noServers = Hint(Loc.T("No servers yet. Add one with the buttons below."));
        private readonly Button _removeServer = new Button { Content = Loc.T("Delete"), VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel _serverForm = new StackPanel();
        private readonly CheckBox _serverEnabled = new CheckBox { Content = Loc.T("Enabled"), Margin = new Thickness(0, 18, 0, 0) };
        private readonly CheckBox _serverKnowledgeBase = new CheckBox { Content = Wrapped(Loc.T("Knowledge base: the agent looks in it first and follows its documents")), Margin = new Thickness(0, 14, 0, 0) };
        private readonly Expander _serverProgram = new Expander { Header = Loc.T("Local program (stdio) instead of an address"), Margin = new Thickness(0, 16, 0, 0) };
        private readonly TextBox _serverName = new TextBox();
        private readonly TextBox _serverUrl = new TextBox();
        private readonly TextBox _serverHeaders = Multiline(50);
        private readonly TextBox _serverCommand = new TextBox();
        private readonly TextBox _serverArgs = new TextBox();
        private readonly TextBox _serverEnv = Multiline(50);
        private readonly Button _serverCheck = new Button { Content = Loc.T("Check the server"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        private readonly TextBlock _serverCheckResult = Note();
        private readonly ComboBox _serverConfirm = new ComboBox { ItemsSource = ConfirmModes(), DisplayMemberPath = "Value", SelectedValuePath = "Key" };
        private readonly CheckBox _allowLocal = new CheckBox
        {
            Content = Wrapped(Loc.T("Allow launching local MCP servers (child processes of the application)")),
            Margin = new Thickness(0, 8, 0, 0),
        };
        private readonly CheckBox _externalMcp = new CheckBox
        {
            Content = Wrapped(Loc.T("Enable the external MCP server")),
            Margin = new Thickness(0, 8, 0, 0),
        };
        private readonly TextBox _externalMcpPort = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 10 };
        private readonly TextBlock _externalMcpStatus = Note();

        // ---- the General tab ----
        private readonly ComboBox _defaultMode = new ComboBox { ItemsSource = new[] { Loc.T("Read only"), Loc.T("Ask first") } };
        private readonly ComboBox _theme = new ComboBox();
        private readonly ComboBox _language = new ComboBox { SelectedValuePath = "Key" };
        private readonly CheckBox _allowUnattended = new CheckBox { Margin = new Thickness(0, 14, 0, 0) };
        private readonly TextBox _allowedDatabases = new TextBox();
        private readonly TextBox _instructions = Multiline(90);
        private readonly CheckBox _saveHistory = new CheckBox { Content = Wrapped(Loc.T("Keep chat history on this computer (encrypted, in your Windows profile)")), Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBox _maxChats = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };

        // One per operation: a check of a server must not interrupt a test of the connection.
        private CancellationTokenSource _fetching;
        private CancellationTokenSource _testing;
        private CancellationTokenSource _checking;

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

            var top = new DockPanel { Margin = new Thickness(Edge, 16, Edge, 6) };
            var agent = new TextBlock { Text = Loc.T("Agent"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Text");
            AutomationProperties.SetLabeledBy(_engine, agent);
            top.Children.Add(agent);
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
            foreach (var box in new[] { _allowLocal, _externalMcp, _saveHistory, _allowUnattended, _alwaysEffort, _filesAnywhere, _webAnyHost, _clearKey, _filesEnabled, _webEnabled, _serverKnowledgeBase })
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
            if (_host.Updates != null || _host.EngineUpdates != null) AddUpdatesTab();
            // A tab that is hidden for the chosen engine must never stay selected: the control selects its first tab (the model tab) by itself when the
            // window opens, and with an external program that left the built-in provider's page on screen with no tab marked.
            _tabs.SelectionChanged += (s, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, _tabs))
                    return;
                EnsureVisibleTab();
                UpdateTestVisibility();
            };
            Loaded += (s, e) => EnsureVisibleTab();
            Grid.SetRow(_tabs, 1);
            root.Children.Add(_tabs);

            // "Test the connection" and its result belong to the model tab but stand in the bottom panel: visible at any scroll position and window size.
            // The result has a row of its own: beside the buttons a long answer would be a narrow column.
            var bottom = new DockPanel { Margin = new Thickness(Edge, 12, Edge, 14), LastChildFill = false };
            _testResult.Margin = new Thickness(0, 0, 0, 10);
            _testResult.MaxHeight = 62;
            _testResult.TextTrimming = TextTrimming.CharacterEllipsis;
            DockPanel.SetDock(_testResult, Dock.Top);
            bottom.Children.Add(_testResult);
            // A long server answer does not fit into the lines at the bottom of the window: the tooltip shows the full text.
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(_testResult, (s, e) => _testResult.ToolTip = string.IsNullOrEmpty(_testResult.Text) ? null : _testResult.Text);
            AutomationProperties.SetAutomationId(_test, UiIds.SettingsTest);
            _test.Click += async (s, e) => await TestConnectionAsync();
            DockPanel.SetDock(_test, Dock.Left);
            bottom.Children.Add(_test);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            var save = new Button { Content = Loc.T("Save"), Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true }.Styled("PrimaryButton");
            AutomationProperties.SetAutomationId(save, UiIds.SettingsSave);
            save.Click += (s, e) => Save();
            var cancel = new Button { Content = Loc.T("Cancel"), Padding = new Thickness(18, 6, 18, 6), IsCancel = true };
            AutomationProperties.SetAutomationId(cancel, UiIds.SettingsCancel);
            cancel.Click += (s, e) => Close(); // IsCancel closes only a window opened with ShowDialog
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            // The line says that the page goes on under the buttons: without it the text looks cut off.
            var bottomEdge = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom }.Themed(Border.BorderBrushProperty, "Border");
            Grid.SetRow(bottomEdge, 2);
            root.Children.Add(bottomEdge);
            Content = root;

            Load();
            Closed += (s, e) =>
            {
                _fetching?.Cancel();
                _testing?.Cancel();
                _checking?.Cancel();
            };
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

            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var remove = new Button { Content = Loc.T("Delete"), Margin = new Thickness(8, 0, 0, 0) };
            var add = new Button { Content = Loc.T("Add"), Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetAutomationId(remove, UiIds.SettingsRemoveProvider);
            AutomationProperties.SetAutomationId(add, UiIds.SettingsAddProvider);
            add.Click += (s, e) => AddProvider();
            remove.Click += (s, e) => RemoveProvider();
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(add);
            AutomationProperties.SetAutomationId(_providers, UiIds.SettingsProvider);
            AutomationProperties.SetName(_providers, Loc.T("Provider"));
            _providers.SelectionChanged += (s, e) => OnProviderSelected();
            row.Children.Add(_providers);
            page.Children.Add(row);
            page.Children.Add(Hint(Loc.T("The provider chosen here is used in the chat; you can also switch it in the model picker under the input box.")));

            AutomationProperties.SetAutomationId(_providerName, UiIds.SettingsProviderName);
            _providerName.TextChanged += (s, e) => OnProviderNameChanged();
            _preset.SelectionChanged += (s, e) => OnPresetSelected();
            page.Children.Add(SideBySide(Labeled(Loc.T("Name"), _providerName), Labeled(Loc.T("Fill from a template"), _preset)));
            page.Children.Add(_presetNote);

            AutomationProperties.SetAutomationId(_baseUrl, UiIds.SettingsBaseUrl);
            _baseUrl.TextChanged += (s, e) => ShowPreset();
            page.Children.Add(Labeled(Loc.T("API address (without /chat/completions)"), _baseUrl));

            AutomationProperties.SetAutomationId(_apiKey, UiIds.SettingsApiKey);
            _apiKey.PasswordChanged += (s, e) =>
            {
                if (_apiKey.Password.Length > 0)
                    _clearKey.IsChecked = false; // a new key replaces the saved one; "delete" would throw both away
            };
            page.Children.Add(Labeled(_apiKeyLabel, _apiKey));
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
            page.Children.Add(Labeled(Loc.T("Model name (pick from the list or type it)"), modelRow, _model));
            page.Children.Add(_modelsResult);
            page.Children.Add(Hint(Loc.T("The model must support tool calling (tools).")));
            AutomationProperties.SetAutomationId(_alwaysEffort, UiIds.SettingsAlwaysEffort);
            page.Children.Add(_alwaysEffort);
            page.Children.Add(Indented(Hint(Loc.T("For all providers. OpenAI, gpt-oss, Gemini and Grok models show it without this switch; other models may ignore the choice."))));

            // Rare fields are collapsed so that the page fits into the window without scrolling.
            var advanced = new StackPanel();
            advanced.Children.Add(Labeled(Loc.T("Extra headers (one per line: Name: value)"), _headers));
            KeepInRange(_timeout, 10, 1800);
            KeepInRange(_toolRounds, 1, 50);
            var limits = new StackPanel { Orientation = Orientation.Horizontal };
            limits.Children.Add(Labeled(Loc.T("Wait for an answer, s"), _timeout));
            limits.Children.Add(new Border { Width = 24 });
            limits.Children.Add(Labeled(Loc.T("Tool rounds per answer"), _toolRounds));
            advanced.Children.Add(limits);
            page.Children.Add(new Expander { Header = Loc.T("Advanced: headers, timeout, number of rounds"), Content = advanced, Margin = new Thickness(0, 18, 0, 0) });
            return page;
        }

        private void ShowToolSources(StackPanel list, IReadOnlyList<ChatToolSourceEntry> sources)
        {
            list.Children.Clear();
            foreach (var source in sources)
            {
                var box = new CheckBox { Content = Wrapped(source.Title), Margin = new Thickness(0, 10, 0, 0), IsChecked = _settings.IsToolSourceEnabled(source.Id, source.Publisher) };
                AutomationProperties.SetName(box, source.Title);
                AutomationProperties.SetAutomationId(box, UiIds.SettingsToolSource(source.Id));
                _toolSources[source] = box;
                list.Children.Add(box);
                if (!string.IsNullOrWhiteSpace(source.Description))
                    list.Children.Add(Indented(Hint(SourceTools.Clip(source.Description.Trim(), 300))));
                if (source.Failure != null)
                    list.Children.Add(Indented(Hint(Loc.F("Module “{0}” is not connected: {1}", source.Title, source.Failure))));
                if (source.Publisher != null)
                    list.Children.Add(Indented(Hint(Loc.F("Add-in: {0}", source.Publisher))));
            }
        }

        private StackPanel BuildAccessPage()
        {
            var page = new StackPanel();
            if (_host.Profile.ToolGroups.Count > 0)
            {
                page.Children.Add(Heading(Loc.F("Tools: {0}", _host.Profile.Branding.AccessHostName), first: true));
                foreach (var group in _host.Profile.ToolGroups)
                {
                    var box = new CheckBox { Content = Wrapped(group.Title), Margin = new Thickness(0, 10, 0, 0) };
                    AutomationProperties.SetName(box, group.Title ?? "");
                    box.IsChecked = _settings.IsToolGroupEnabled(_host.Profile, group.Id);
                    AutomationProperties.SetAutomationId(box, UiIds.SettingsToolGroup(group.Id));
                    _toolGroups[group.Id] = box;
                    page.Children.Add(box);
                    if (!string.IsNullOrWhiteSpace(group.Hint))
                        page.Children.Add(Indented(Hint(group.Hint)));
                }
            }

            if (_host.HasToolSources)
            {
                page.Children.Add(Heading(Loc.T("Connected modules"), first: page.Children.Count == 0));
                page.Children.Add(Hint(Loc.T("A module runs inside the application with the same rights as the application; whatever it reads goes to the selected agent and to the provider of its model. Only switch on modules you trust. Writing, if the module can do it, goes through a card (except in “No confirmations” mode).")));
                var list = new StackPanel();
                list.Children.Add(Hint(Loc.T("Checking…")));
                page.Children.Add(list);
                // The modules are foreign code and may answer slowly: the window opens without them.
                _host.FindToolSourcesAsync().ContinueWith(found => Dispatcher.BeginInvoke(new Action(() => ShowToolSources(list, found.Result))),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }

            if (_host.HasModule(ModuleIds.Files))
            {
            page.Children.Add(Heading(Loc.T("Files"), first: page.Children.Count == 0));
            AutomationProperties.SetAutomationId(_filesEnabled, UiIds.SettingsFilesEnabled);
            page.Children.Add(_filesEnabled);
            AutomationProperties.SetAutomationId(_folders, UiIds.SettingsFolders);
            AutomationProperties.SetAutomationId(_filesAnywhere, UiIds.SettingsFilesAnywhere);
            AutomationProperties.SetAutomationId(_maxReadKb, UiIds.SettingsMaxReadKb);
            KeepInRange(_maxReadKb, 1, 4096);
            page.Children.Add(Dependent(_filesEnabled,
                Labeled(Loc.T("Folders"), _folders),
                Hint(Loc.T("One folder per line: “path” lets the agent read, “path ; write” also lets it change files. For any other folder the agent asks with a card, and “Always allow” adds it to this list.")),
                _filesAnywhere,
                Indented(Hint(Loc.T("The agent reads any folder without a card. This opens reading only: to change files it still needs “; write” in the list or your permission on a card."))),
                Labeled(Loc.T("The agent gets at most this many KB per file read"), _maxReadKb)));
            page.Children.Add(Hint(Loc.T("Everything the agent reads goes to the model of the selected provider: do not open folders with data that must not leave the company. Changing files also needs the “Ask first” mode, and every change is confirmed with a card (except in “No confirmations” mode). The folder with settings and chat history is always closed."), 14));
            }

            if (_host.HasModule(ModuleIds.Web))
            {
            page.Children.Add(Heading(Loc.T("Network"), first: page.Children.Count == 0));
            AutomationProperties.SetAutomationId(_webEnabled, UiIds.SettingsWebEnabled);
            page.Children.Add(_webEnabled);
            AutomationProperties.SetAutomationId(_webHosts, UiIds.SettingsWebHosts);
            AutomationProperties.SetAutomationId(_webAnyHost, UiIds.SettingsWebAnyHost);
            page.Children.Add(Dependent(_webEnabled,
                Labeled(Loc.T("Trusted hosts"), _webHosts),
                Hint(Loc.T("One per line, *.corp.local is allowed. The agent opens these hosts without asking; any other host needs your confirmation on a card.")),
                _webAnyHost,
                Indented(Hint(Loc.T("No address needs a card any more, internal ones included. Use it only on a trusted network and with a provider you trust.")))));
            page.Children.Add(Hint(Loc.T("Pages are only read (GET). A page may contain malicious instructions for the model, so it is better to keep writes confirmed."), 14));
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
            AutomationProperties.SetName(_servers, Loc.T("MCP servers"));
            _noServers.Margin = new Thickness(8, 6, 8, 6);
            var listHost = new Grid();
            listHost.Children.Add(_noServers);
            listHost.Children.Add(_servers);
            page.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RadiusControl), BorderThickness = new Thickness(1), Padding = new Thickness(4), Margin = new Thickness(0, 10, 0, 0), Child = listHost }
                .Themed(Border.BackgroundProperty, "Raised").Themed(Border.BorderBrushProperty, "Border"));

            var add = new Button { Content = Loc.T("Add a server"), Margin = new Thickness(0, 0, 8, 6) };
            AutomationProperties.SetAutomationId(add, UiIds.SettingsAddServer);
            AutomationProperties.SetAutomationId(_removeServer, UiIds.SettingsRemoveServer);
            add.Click += (s, e) => AddServer();
            _removeServer.Click += (s, e) => RemoveServer();
            var addKnowledge = new Button { Content = Loc.T("Add a knowledge base…"), Margin = new Thickness(0, 0, 8, 6) };
            AutomationProperties.SetAutomationId(addKnowledge, UiIds.SettingsAddKnowledgeBase);
            addKnowledge.Click += (s, e) => AddKnowledgeBase();
            var desktop = new Button { Content = "DeskDive…", Margin = new Thickness(0, 0, 8, 6) };
            AutomationProperties.SetAutomationId(desktop, "SettingsDeskDive");
            desktop.Click += (s, e) => AddDeskDive();
            var additions = new WrapPanel();
            additions.Children.Add(add);
            additions.Children.Add(addKnowledge);
            additions.Children.Add(desktop);
            // Deleting stands apart from adding, like in the row of the provider.
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(_removeServer, Dock.Right);
            row.Children.Add(_removeServer);
            row.Children.Add(additions);
            page.Children.Add(row);

            _serverForm.Children.Add(_serverEnabled);
            AutomationProperties.SetAutomationId(_serverName, UiIds.SettingsServerName);
            _serverName.TextChanged += (s, e) => OnServerNameChanged();
            _serverForm.Children.Add(Labeled(Loc.T("Name (Latin letters, digits, “_” and “-”)"), _serverName));
            AutomationProperties.SetAutomationId(_serverUrl, UiIds.SettingsServerUrl);
            _serverForm.Children.Add(Labeled(Loc.T("MCP server address over HTTP (for example http://rag.corp.local/mcp)"), _serverUrl));
            _serverForm.Children.Add(Labeled(Loc.T("Headers (one per line: Name: value; values are encrypted)"), _serverHeaders));
            AutomationProperties.SetAutomationId(_serverCommand, UiIds.SettingsServerCommand);
            _serverForm.Children.Add(Labeled(Loc.T("Call confirmation"), _serverConfirm));
            AutomationProperties.SetAutomationId(_serverKnowledgeBase, UiIds.SettingsServerKnowledgeBase);
            _serverForm.Children.Add(_serverKnowledgeBase);
            var program = new StackPanel();
            program.Children.Add(Labeled(Loc.T("Program, for example npx"), _serverCommand));
            program.Children.Add(Hint(Loc.T("It runs only if “Allow launching local MCP servers” is on, see below.")));
            program.Children.Add(Labeled(Loc.T("Program arguments"), _serverArgs));
            program.Children.Add(Labeled(Loc.T("Program environment variables (NAME=value; keys are encrypted)"), _serverEnv));
            _serverProgram.Content = program;
            _serverForm.Children.Add(_serverProgram);
            AutomationProperties.SetAutomationId(_serverCheck, UiIds.SettingsCheckServer);
            _serverCheck.Click += async (s, e) => await CheckServerAsync();
            _serverForm.Children.Add(_serverCheck);
            _serverForm.Children.Add(_serverCheckResult);
            page.Children.Add(_serverForm);

            AutomationProperties.SetAutomationId(_allowLocal, UiIds.SettingsAllowLocalMcp);
            page.Children.Add(Heading(Loc.T("Local servers")));
            page.Children.Add(_allowLocal);
            page.Children.Add(Indented(Hint(Loc.T("A local server is a separate program on your computer that the application starts as a child process. ") +
                                   Loc.T("In many companies security policy forbids running unapproved programs: turn this on only if it is allowed. ") +
                                   Loc.T("Servers over the network do not depend on this box."))));

            }

            if (_host.HasModule(ModuleIds.ExternalMcp))
            {
                page.Children.Add(Heading(Loc.T("External MCP"), first: page.Children.Count == 0));
                AutomationProperties.SetAutomationId(_externalMcp, UiIds.SettingsExternalMcp);
                page.Children.Add(_externalMcp);
                page.Children.Add(Indented(Hint(Loc.T("External MCP agents connect over HTTP on the loopback interface (127.0.0.1) to the tools of this application. Writes still follow the access mode and the confirmation cards of the chat."))));
                AutomationProperties.SetAutomationId(_externalMcpPort, UiIds.SettingsExternalMcpPort);
                page.Children.Add(Dependent(_externalMcp, Labeled(Loc.T("Port"), _externalMcpPort)));
                page.Children.Add(Indented(_externalMcpStatus));
                _externalMcp.Checked += (s, e) => UpdateExternalMcpStatus();
                _externalMcp.Unchecked += (s, e) => UpdateExternalMcpStatus();
                _externalMcpPort.TextChanged += (s, e) => UpdateExternalMcpStatus();
            }

            if (_host.HasModule(ModuleIds.UserContent))
            {
            page.Children.Add(Heading(Loc.T("Instructions and commands"), first: page.Children.Count == 0));
            var folders = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var instructions = new Button { Content = Loc.T("Instructions folder"), Margin = new Thickness(0, 0, 8, 6) };
            var commands = new Button { Content = Loc.T("Commands folder"), Margin = new Thickness(0, 0, 0, 6) };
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
            page.Children.Add(Heading(Loc.T("Appearance"), first: true));
            AutomationProperties.SetAutomationId(_theme, UiIds.SettingsTheme);
            AutomationProperties.SetAutomationId(_language, UiIds.SettingsLanguage);
            page.Children.Add(SideBySide(Labeled(Loc.T("Appearance theme"), _theme), Labeled(Loc.T("Interface language"), _language)));
            page.Children.Add(Hint(Loc.F("“Like {0}”: the language is taken from where the chat runs. The language changes right after “Save”; messages already written stay in their own language.", _host.Profile.Branding.LanguageFollowName)));

            page.Children.Add(Heading(Loc.T("Writing and instructions")));
            page.Children.Add(Labeled(Loc.T("Mode when a chat opens"), _defaultMode));
            if (_host.Profile.OfferUnattendedWrites)
            {
                AutomationProperties.SetAutomationId(_allowUnattended, UiIds.SettingsAllowUnattended);
                page.Children.Add(_allowUnattended);
                page.Children.Add(Indented(Hint(Loc.T("Then the Mode list under the input box gets a “No confirmations” item: the agent changes data right away, with no cards. Use it on test data. The mode itself is not kept between runs."))));
            }
            page.Children.Add(Labeled(_host.Profile.Branding.AllowedContextLabel, _allowedDatabases));
            page.Children.Add(Labeled(Loc.T("Extra instructions for the agent (company terminology, answer rules)"), _instructions));

            page.Children.Add(Heading(Loc.T("Chat history")));
            AutomationProperties.SetAutomationId(_saveHistory, UiIds.SettingsSaveHistory);
            page.Children.Add(_saveHistory);
            AutomationProperties.SetAutomationId(_maxChats, UiIds.SettingsMaxChats);
            KeepInRange(_maxChats, 10, 5000);
            page.Children.Add(Dependent(_saveHistory, Labeled(Loc.T("How many chats to keep (older ones are deleted)"), _maxChats)));
            page.Children.Add(Hint(Loc.T("If turned off, new chats are not written to disk; saved ones stay. You can delete everything at once with the button in the chat list on the left."), 14));

            page.Children.Add(Heading(Loc.T("Diagnostics")));
            var logs = new Button { Content = Loc.T("Logs folder"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            logs.Click += (s, e) => OpenFolder(_host.Paths.Logs);
            page.Children.Add(logs);
            return page;
        }

        private void UpdatePanels()
        {
            var id = SelectedEngine;
            var builtIn = id == EngineIds.BuiltIn;
            _modelTab.Visibility = _accessTab.Visibility = _extensionsTab.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            UpdateExternalPanels(id, builtIn);

            EnsureVisibleTab();
            UpdateTestVisibility();
        }

        /// <summary>The test sends a message to the model of the model tab: on the other tabs it would look like a check of what they show.</summary>
        private void UpdateTestVisibility()
        {
            var shown = ReferenceEquals(_tabs.SelectedItem, _modelTab) && SelectedEngine == EngineIds.BuiltIn;
            _test.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown)
                _testResult.ClearValue(VisibilityProperty); // an empty line hides itself, see Note
            else
                _testResult.Visibility = Visibility.Collapsed;
        }

        private string SelectedEngine => (string)_engine.SelectedValue ?? EngineIds.BuiltIn;

        private bool HasAccess => _host.HasModule(ModuleIds.Files) || _host.HasModule(ModuleIds.Web) || _host.Profile.ToolGroups.Count > 0 || _host.HasToolSources;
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
                ConfirmDialog.Notify(this, Title, Loc.T("At least one provider must remain. Change it, or add another and delete this one."));
                return;
            }
            var question = Loc.F("Delete the provider “{0}” together with its saved key?", string.IsNullOrWhiteSpace(_provider.Name) ? Loc.T("unnamed") : _provider.Name);
            if (!ConfirmDialog.Ask(this, Title, question, Loc.T("Delete"), danger: true))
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
            _presetNote.Text = (Loc.F("The address is filled in from the template “{0}”.", preset.Name) + " " + (preset.Note ?? (preset.NeedsKey ? "" : Loc.T("No key needed.")))).Trim();
        }

        /// <summary>The template list shows the template the address belongs to. An address changed by hand belongs to none, and the same template can be chosen again.</summary>
        private void ShowPreset()
        {
            var was = _loading;
            _loading = true;
            try
            {
                _preset.SelectedItem = ProviderPreset.ForAddress(_baseUrl.Text);
            }
            finally
            {
                _loading = was;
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
            _clearKey.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;
            _apiKeyLabel.Text = hasKey ? Loc.T("API key (leave empty to keep the current one)") : Loc.T("API key");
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

            _fetching?.Cancel();
            var cancellation = _fetching = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            SetBusy(_fetchModels, true);
            _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _modelsResult.Text = Loc.T("Requesting the list…");
            try
            {
                List<string> models;
                using (var http = _host.CreateHttpClient())
                    models = await Task.Run(() => new OpenAiChatClient(http, provider).ListModelsAsync(cancellation.Token));

                provider.Models = models;
                if (!ReferenceEquals(_provider, provider))
                    return; // another provider is on screen by now: the answer is not about it
                var text = _model.Text;
                _model.ItemsSource = new List<string>(models);
                _model.Text = text;
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Success");
                _modelsResult.Text = models.Count == 0
                    ? Loc.T("The provider returned an empty list: type the model name by hand.")
                    : Loc.F("Models received: {0}. Pick the one you need in the list.", models.Count);
            }
            catch (Exception ex) when ((ex is AgentException || ex is OperationCanceledException) && !ReferenceEquals(_provider, provider))
            {
                // Another provider is on screen by now: the error is not about it.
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
                SetBusy(_fetchModels, false);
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

            _testing?.Cancel();
            var cancellation = _testing = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            SetBusy(_test, true);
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
                if (!ReferenceEquals(_provider, provider))
                    return; // another provider is on screen by now: the answer is not about it
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Success");
                _testResult.Text = Loc.F("The connection works, {0} ms. The model answered: “{1}”.", timer.ElapsedMilliseconds, answer.Length > 80 ? answer.Substring(0, 80) + "…" : answer);
            }
            catch (Exception ex) when ((ex is AgentException || ex is OperationCanceledException) && !ReferenceEquals(_provider, provider))
            {
                // Another provider is on screen by now: the error is not about it.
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
                SetBusy(_test, false);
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
            _checking?.Cancel();
            var cancellation = _checking = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            SetBusy(_serverCheck, true);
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
                // The window closed or the time is over: "Checking…" must not stay.
                if (ReferenceEquals(_server, server))
                    _serverCheckResult.Text = "";
            }
            finally
            {
                SetBusy(_serverCheck, false);
            }
        }

        private void RemoveServer()
        {
            if (_server == null)
                return;
            if (!ConfirmDialog.Ask(this, Title, Loc.F("Delete the server “{0}” from the settings?", _server.Name), Loc.T("Delete"), danger: true))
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
                _serverForm.Visibility = _server != null ? Visibility.Visible : Visibility.Collapsed;
                _removeServer.IsEnabled = _server != null;
                _noServers.Visibility = _settings.McpServers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                _serverProgram.IsExpanded = !string.IsNullOrWhiteSpace(_server?.Command);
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
            foreach (var pair in _toolSources)
            {
                result.SetToolSource(pair.Key.Id, pair.Value.IsChecked == true, pair.Key.Publisher);
                result.KnownToolSources.Add(ChatSettings.KnownToolSourceKey(pair.Key.Id, pair.Key.Publisher)); // seen here, no need to tell about it in the chat
            }
            if (_host.HasModule(ModuleIds.ExternalMcp))
            {
                int port;
                var validPort = TryReadExternalMcpPort(out port);
                result.ExternalMcp = new ExternalMcpSettings
                {
                    Enabled = _externalMcp.IsChecked == true,
                    // A wrong port of a server that is off must not stop Save: the field cannot be corrected while it is disabled.
                    Port = validPort ? port : _externalMcp.IsChecked == true ? 0 : ExternalMcpSettings.NormalizePort(_settings.ExternalMcp.Port),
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
            if (_updatesTab != null) result.CheckHostUpdates = _autoUpdates.IsChecked == true;
            result.SaveHistory = _saveHistory.IsChecked == true;
            result.HistoryMaxChats = ParseInt(_maxChats.Text, _settings.HistoryMaxChats, 10, 5000);
            return result;
        }

        private void Save()
        {
            var settings = Collect();
            var problem = Validate(settings, out var place);
            if (problem != null)
            {
                var field = place(); // the message appears over the field it is about, not over whatever tab was open
                ConfirmDialog.Notify(this, Title, problem);
                field?.Focus();
                return;
            }
            try
            {
                _host.ApplySettings(settings);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ConfirmDialog.Notify(this, Title, Loc.F("Could not save the settings: {0}", ex.Message));
                return;
            }
            if (_host.HasModule(ModuleIds.ExternalMcp) && settings.ExternalMcp.Enabled && !string.IsNullOrEmpty(_host.ExternalMcpError))
                ConfirmDialog.Notify(this, Title, Loc.F("The server could not start: {0}", _host.ExternalMcpError));
            Close();
        }

        /// <param name="settings">What is about to be saved.</param>
        /// <param name="place">Opens the tab and the entry the problem is in and returns the field to correct.</param>
        private string Validate(ChatSettings settings, out Func<Control> place)
        {
            foreach (var provider in settings.Providers.Where(p => !string.IsNullOrWhiteSpace(p.BaseUrl)))
            {
                place = () =>
                {
                    ShowTab("model");
                    _providers.SelectedItem = _settings.Providers.FirstOrDefault(p => p.Id == provider.Id) ?? _provider;
                    return _baseUrl;
                };
                try
                {
                    OpenAiChatClient.EndpointOf(provider.BaseUrl);
                }
                catch (AgentException ex)
                {
                    return Loc.F("Provider “{0}”: {1}", provider.Name, ex.Message);
                }
            }

            place = () =>
            {
                ShowTab("access");
                return _folders;
            };
            foreach (var folder in settings.Files.Folders.Where(f => settings.Files.Enabled)) // while the access is off the list is only kept and cannot be edited
            {
                if (!Path.IsPathRooted(folder.Path))
                    return Loc.F("The folder “{0}” is not a full path. Example: C:\\Projects\\docs", folder.Path);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var server in settings.McpServers)
            {
                var name = server.Name ?? "";
                var index = settings.McpServers.IndexOf(server);
                Func<Control> At(Control field) => () =>
                {
                    ShowTab("extensions");
                    _servers.SelectedIndex = index; // the settings being saved are a copy with the same order
                    return field;
                };
                place = At(_serverName);
                if (!ServerNamePattern.IsMatch(name))
                    return Loc.F("The MCP server name “{0}” is not valid: only Latin letters, digits, “_” and “-”, up to 32 characters.", name);
                if (!seen.Add(name))
                    return Loc.F("Two MCP servers are named “{0}”. Names must differ.", name);
                if (!server.Enabled)
                    continue;
                place = At(_serverUrl);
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
                    place = At(_allowLocal);
                    return Loc.F("MCP server “{0}” runs a local program, but running local servers is turned off. Turn it on in the “Extensions” tab or disable the server.", name);
                }
            }

            place = () =>
            {
                ShowTab("extensions");
                return _externalMcpPort;
            };
            if (_host.HasModule(ModuleIds.ExternalMcp)
                && (settings.ExternalMcp == null || settings.ExternalMcp.Port < ExternalMcpSettings.MinPort || settings.ExternalMcp.Port > ExternalMcpSettings.MaxPort))
                return Loc.F("The port must be a number from {0} to {1}.", ExternalMcpSettings.MinPort, ExternalMcpSettings.MaxPort);

            place = () =>
            {
                ShowTab("external");
                return null;
            };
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
            var valid = TryReadExternalMcpPort(out port);
            _externalMcpStatus.SetResourceReference(TextBlock.ForegroundProperty, valid ? "Muted" : "Danger");
            if (!valid)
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
                    _externalMcpStatus.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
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
                ConfirmDialog.Notify(this, Title, Loc.F("Could not open the folder {0}: {1}", folder, ex.Message));
            }
        }

        /// <summary>A disabled button loses the keyboard focus, and the next Tab would start from the top of the window: the focus comes back with the button.</summary>
        private void SetBusy(Button button, bool busy)
        {
            if (busy)
            {
                button.Tag = button.IsKeyboardFocused;
                button.IsEnabled = false;
                return;
            }
            button.IsEnabled = true;
            if (true.Equals(button.Tag) && IsActive && (Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this)))
                button.Focus();
        }

        /// <summary>A number out of range is corrected when the field is left: the user sees what will be saved.</summary>
        private static void KeepInRange(TextBox box, int min, int max)
        {
            var last = min;
            box.GotKeyboardFocus += (s, e) => last = ParseInt(box.Text, last, min, max);
            box.LostKeyboardFocus += (s, e) => box.Text = ParseInt(box.Text, last, min, max).ToString();
        }

        /// <summary>The list item's name for UI Automation: without it screen readers and auto-tests see only the type name ("System.Windows.Controls.ListBoxItem").</summary>
        private static void NameItems(ItemsControl control, string path, Type containerType)
        {
            var themed = containerType == typeof(ComboBoxItem) ? "ThemedComboBoxItem" : "ThemedListBoxItem";
            var style = new Style(containerType) { BasedOn = ChatTheme.Style(themed) };
            style.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(path)));
            if (containerType == typeof(ListBoxItem))
                style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 6, 8, 6)));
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
            const double scrollBar = 12; // the width of ThinScrollBar in Theme.xaml
            content.Margin = new Thickness(TabPadding, 4, TabPadding, 20);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
            // The scroll bar stands in the right margin: the fields keep their width and their edge when it appears.
            scroll.ScrollChanged += (s, e) =>
            {
                var right = scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? TabPadding - scrollBar : TabPadding;
                if (content.Margin.Right != right)
                    content.Margin = new Thickness(TabPadding, 4, right, 20);
            };
            return scroll;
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
            Margin = new Thickness(0, first ? 14 : 30, 0, 4),
        }.Themed(TextBlock.ForegroundProperty, "Text");

        private static TextBlock Hint(string text, double above = 5) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = Ui.Small,
            LineHeight = 17,
            Margin = new Thickness(0, above, 0, 0),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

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

        /// <summary>A long checkbox caption wraps to the second line instead of being cut by the window edge.</summary>
        private static TextBlock Wrapped(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

        /// <summary>A line for the outcome of an action. While it is empty it takes no space.</summary>
        private static TextBlock Note() => new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = Ui.Small,
            Margin = new Thickness(0, 6, 0, 0),
            Style = HiddenWhenEmpty(),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

        private static Style HiddenWhenEmpty()
        {
            var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
            empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
            var style = new Style(typeof(TextBlock));
            style.Triggers.Add(empty);
            return style;
        }

        /// <summary>The caption of a field: the text colour, so that it differs from the grey hints.</summary>
        private static TextBlock Label(string text) =>
            new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, "Text");

        private static FrameworkElement Labeled(string label, UIElement control, UIElement field = null) => Labeled(Label(label), control, field);

        /// <summary>A caption above a control. <paramref name="field"/> is the one the caption names when the control is a row with a button.</summary>
        private static FrameworkElement Labeled(TextBlock label, UIElement control, UIElement field = null)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            panel.Children.Add(label);
            panel.Children.Add(control);
            AutomationProperties.SetLabeledBy(field ?? control, label);
            return panel;
        }

        private static Grid SideBySide(UIElement left, UIElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 2);
            grid.Children.Add(left);
            grid.Children.Add(right);
            return grid;
        }

        /// <summary>Moves an element under the caption of the checkbox above it.</summary>
        private static T Indented<T>(T element) where T : FrameworkElement
        {
            var margin = element.Margin;
            element.Margin = new Thickness(26, margin.Top, margin.Right, margin.Bottom);
            return element;
        }

        /// <summary>What a switch turns on stands under it and cannot be edited while it is off. Saving keeps the values either way.</summary>
        private static StackPanel Dependent(CheckBox parent, params UIElement[] children)
        {
            var panel = Indented(new StackPanel());
            foreach (var child in children)
                panel.Children.Add(child);
            panel.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = parent });
            return panel;
        }
    }
}
