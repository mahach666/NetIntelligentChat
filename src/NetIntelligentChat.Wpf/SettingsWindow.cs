using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Окно настроек во вкладках: модель и провайдеры, доступ к файлам и сети, расширения (MCP), внешний движок, общее.
    /// Окно работает с копией настроек; в приложение и на диск изменения попадают только по кнопке «Сохранить». Разметка в коде.
    /// </summary>
    internal sealed partial class SettingsWindow : Window
    {
        private static readonly Regex ServerNamePattern = new Regex("^[A-Za-z0-9_-]{1,32}$", RegexOptions.Compiled);

        private static readonly KeyValuePair<string, string>[] ConfirmModes =
        {
            new KeyValuePair<string, string>(McpConfirm.Ask, "Спрашивать перед каждым вызовом"),
            new KeyValuePair<string, string>(McpConfirm.ReadOnlyAuto, "Без вопроса только инструменты «только чтение»"),
            new KeyValuePair<string, string>(McpConfirm.Never, "Не спрашивать (доверенный сервер)"),
        };

        private readonly ChatHost _host;
        private readonly ChatSettings _settings;
        private bool _loading;

        private readonly ComboBox _engine = new ComboBox();
        private readonly TabControl _tabs = new TabControl { Margin = new Thickness(12, 4, 12, 0) };
        private readonly TabItem _modelTab = new TabItem { Header = "Модель" };
        private readonly TabItem _accessTab = new TabItem { Header = "Доступ" };
        private readonly TabItem _extensionsTab = new TabItem { Header = "Расширения" };
        private readonly TabItem _generalTab = new TabItem { Header = "Общее" };

        // ---- вкладка «Модель» ----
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
        private readonly Button _fetchModels = new Button { Content = "Получить список", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _modelsResult = Note();
        private readonly TextBox _timeout = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox _toolRounds = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _test = new Button { Content = "Проверить подключение", Padding = new Thickness(12, 4, 12, 4) };
        private readonly TextBlock _testResult = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

        // ---- вкладка «Доступ» ----
        private readonly CheckBox _filesEnabled = new CheckBox { Content = "Разрешить агенту работать с файлами на этом компьютере" };
        private readonly TextBox _folders = Multiline(110);
        private readonly TextBox _maxReadKb = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly CheckBox _webEnabled = new CheckBox { Content = "Разрешить агенту читать страницы по сети (инструмент web_fetch)" };
        private readonly Dictionary<string, CheckBox> _toolGroups = new Dictionary<string, CheckBox>();
        private readonly TextBox _webHosts = Multiline(80);

        // ---- вкладка «Расширения» ----
        private McpServerSetting _server;
        private readonly ListBox _servers = new ListBox { DisplayMemberPath = "Name", Height = 90 };
        private readonly StackPanel _serverForm = new StackPanel();
        private readonly CheckBox _serverEnabled = new CheckBox { Content = "Включён" };
        private readonly TextBox _serverName = new TextBox();
        private readonly TextBox _serverUrl = new TextBox();
        private readonly TextBox _serverHeaders = Multiline(50);
        private readonly TextBox _serverCommand = new TextBox();
        private readonly TextBox _serverArgs = new TextBox();
        private readonly TextBox _serverEnv = Multiline(50);
        private readonly ComboBox _serverConfirm = new ComboBox { ItemsSource = ConfirmModes, DisplayMemberPath = "Value", SelectedValuePath = "Key" };
        private readonly CheckBox _allowLocal = new CheckBox
        {
            Content = Wrapped("Разрешить запуск локальных серверов MCP (дочерние процессы приложения)"),
            Margin = new Thickness(0, 4, 0, 0),
        };

        // ---- вкладка «Общее» ----
        private readonly ComboBox _defaultMode = new ComboBox { ItemsSource = new[] { "Только чтение", "Запись с подтверждением" } };
        private readonly ComboBox _theme = new ComboBox();
        private readonly TextBox _allowedDatabases = new TextBox();
        private readonly TextBox _instructions = Multiline(90);
        private readonly CheckBox _saveHistory = new CheckBox { Content = Wrapped("Сохранять историю чатов на этом компьютере (зашифрованно, в вашем профиле Windows)") };
        private readonly TextBox _maxChats = new TextBox { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };

        private CancellationTokenSource _network;

        public SettingsWindow(ChatHost host)
        {
            _host = host;
            _settings = host.Settings.Clone();

            Title = "Чат с ИИ: настройки";
            Width = 760;
            Height = Math.Min(740, SystemParameters.WorkArea.Height * 0.92);
            MinWidth = 600;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            _theme.ItemsSource = new[] { "Как в " + host.Profile.Branding.ThemeFollowName, "Светлая", "Тёмная" };
            ChatTheme.Apply(host.Settings.Theme);
            ChatTheme.Attach(this);
            FontFamily = UiKit.Font;
            FontSize = 13.5;
            this.Themed(BackgroundProperty, "Bg");
            SetResourceReference(ForegroundProperty, "Text");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new StackPanel { Margin = new Thickness(16, 12, 16, 4) };
            top.Children.Add(new TextBlock { Text = "Агент", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) }.Themed(TextBlock.ForegroundProperty, "Text"));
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
            foreach (var box in new[] { _allowLocal, _saveHistory })
                AutomationProperties.SetName(box, ((TextBlock)box.Content).Text); // имя флажка для UIA не зависит от вложенного текстового блока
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
                top.Children.Add(Hint("Встроенный агент работает внутри приложения без внешних программ. OpenCode и Goose ставятся отдельно и в чат не входят."));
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
            Grid.SetRow(_tabs, 1);
            root.Children.Add(_tabs);

            // «Проверить подключение» и его результат живут в нижней панели: видны на любой вкладке и при любом размере окна.
            var bottom = new Grid { Margin = new Thickness(16, 8, 16, 12) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _testResult.Margin = new Thickness(0, 0, 12, 0);
            _testResult.VerticalAlignment = VerticalAlignment.Center;
            _testResult.MaxHeight = 62;
            _testResult.TextTrimming = TextTrimming.CharacterEllipsis;
            bottom.Children.Add(_testResult);
            // Длинный ответ сервера не помещается в строки внизу окна: полный текст показывает подсказка.
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(_testResult, (s, e) => _testResult.ToolTip = string.IsNullOrEmpty(_testResult.Text) ? null : _testResult.Text);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(buttons, 1);
            bottom.Children.Add(buttons);
            AutomationProperties.SetAutomationId(_test, UiIds.SettingsTest);
            _test.Margin = new Thickness(0, 0, 8, 0);
            _test.Click += async (s, e) => await TestConnectionAsync();
            buttons.Children.Add(_test);
            var logs = new Button { Content = "Папка журналов", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 16, 0) };
            logs.Click += (s, e) => OpenFolder(_host.Paths.Logs);
            var save = new Button { Content = "Сохранить", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true }.Styled("PrimaryButton");
            AutomationProperties.SetAutomationId(save, UiIds.SettingsSave);
            save.Click += (s, e) => Save();
            var cancel = new Button { Content = "Отмена", Padding = new Thickness(18, 6, 18, 6), IsCancel = true };
            AutomationProperties.SetAutomationId(cancel, UiIds.SettingsCancel);
            buttons.Children.Add(logs);
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);
            Content = root;

            Load();
            Closed += (s, e) => _network?.Cancel();
        }

        /// <summary>Открывает нужную вкладку: model, access, extensions, external или general.</summary>
        public void ShowTab(string name)
        {
            TabItem tab = null;
            switch (name)
            {
                case "model": tab = _modelTab; break;
                case "access": tab = _accessTab; break;
                case "extensions": tab = _extensionsTab; break;
                case "external": ExternalTab(ref tab); break;
                case "general": tab = _generalTab; break;
            }
            if (tab != null && tab.Visibility == Visibility.Visible)
                _tabs.SelectedItem = tab;
        }

        // ================= разметка вкладок =================

        private StackPanel BuildModelPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading("Провайдер", first: true));

            var row = new DockPanel();
            var remove = new Button { Content = "Удалить", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            var add = new Button { Content = "Добавить", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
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
            page.Children.Add(Hint("Выбранный здесь провайдер используется в чате; его можно переключить и в окне выбора модели под полем ввода."));

            AutomationProperties.SetAutomationId(_providerName, UiIds.SettingsProviderName);
            _providerName.TextChanged += (s, e) => OnProviderNameChanged();
            _preset.SelectionChanged += (s, e) => OnPresetSelected();
            var identity = new Grid();
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var nameField = Labeled("Название", _providerName);
            var presetField = Labeled("Заполнить по шаблону", _preset);
            Grid.SetColumn(presetField, 2);
            identity.Children.Add(nameField);
            identity.Children.Add(presetField);
            page.Children.Add(identity);
            page.Children.Add(_presetNote);

            AutomationProperties.SetAutomationId(_baseUrl, UiIds.SettingsBaseUrl);
            page.Children.Add(Labeled("Адрес API (без /chat/completions)", _baseUrl));

            AutomationProperties.SetAutomationId(_apiKey, UiIds.SettingsApiKey);
            page.Children.Add(Labeled("Ключ API (оставьте пустым, чтобы не менять)", _apiKey));
            page.Children.Add(_clearKey);
            page.Children.Add(Hint("Ключ хранится зашифрованно (DPAPI) и в журнал не попадает. Для локальных моделей он не нужен."));

            page.Children.Add(Heading("Модель"));
            var modelRow = new DockPanel();
            DockPanel.SetDock(_fetchModels, Dock.Right);
            AutomationProperties.SetAutomationId(_fetchModels, UiIds.SettingsFetchModels);
            _fetchModels.Click += async (s, e) => await FetchModelsAsync();
            AutomationProperties.SetAutomationId(_model, UiIds.SettingsModel);
            modelRow.Children.Add(_fetchModels);
            modelRow.Children.Add(_model);
            page.Children.Add(Labeled("Имя модели (выберите из списка или введите вручную)", modelRow));
            page.Children.Add(_modelsResult);
            page.Children.Add(Hint("Модель должна поддерживать вызов инструментов (tools)."));

            // Редкие поля свёрнуты, чтобы кнопка проверки и её результат помещались в окно без прокрутки.
            var advanced = new StackPanel();
            advanced.Children.Add(Labeled("Дополнительные заголовки (по одному в строке: Имя: значение)", _headers));
            var limits = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            limits.Children.Add(Labeled("Ожидание ответа, с", _timeout));
            limits.Children.Add(new Border { Width = 24 });
            limits.Children.Add(Labeled("Раундов инструментов за ответ", _toolRounds));
            advanced.Children.Add(limits);
            page.Children.Add(new Expander { Header = "Дополнительно: заголовки, ожидание, число раундов", Content = advanced, Margin = new Thickness(0, 14, 0, 0) });
            return page;
        }

        private StackPanel BuildAccessPage()
        {
            var page = new StackPanel();
            var firstSection = true;
            if (_host.Profile.ToolGroups.Count > 0)
            {
                page.Children.Add(Heading("Инструменты: " + _host.Profile.Branding.AccessHostName, first: true));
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
                page.Children.Add(Heading("Подключённые модули", first: firstSection));
                firstSection = false;
                foreach (var source in sources)
                {
                    var key = ChatSettings.ToolSourceKey(source.Id);
                    var box = new CheckBox { Content = source.Title, Margin = new Thickness(0, 4, 0, 0), IsChecked = _settings.IsToolSourceEnabled(source.Id) };
                    AutomationProperties.SetAutomationId(box, UiIds.SettingsToolSource(source.Id));
                    _toolGroups[key] = box;
                    page.Children.Add(box);
                    page.Children.Add(Hint((string.IsNullOrWhiteSpace(source.Description) ? "" : source.Description.Trim() + " ") +
                                           "Модуль работает внутри приложения с теми же правами, что и приложение; что он читает, уходит модели выбранного провайдера. " +
                                           "Включайте только модули, которым доверяете. Запись, если модуль её умеет, идёт через карточку."));
                }
            }

            if (_host.HasModule(ModuleIds.Files))
            {
            page.Children.Add(Heading("Файлы", first: firstSection));
            firstSection = false;
            AutomationProperties.SetAutomationId(_filesEnabled, UiIds.SettingsFilesEnabled);
            page.Children.Add(_filesEnabled);
            AutomationProperties.SetAutomationId(_folders, UiIds.SettingsFolders);
            page.Children.Add(Labeled("Папки (по одной в строке: «путь» — только чтение, «путь ; запись» — с правом менять файлы)", _folders));
            AutomationProperties.SetAutomationId(_maxReadKb, UiIds.SettingsMaxReadKb);
            page.Children.Add(Labeled("За одно чтение файла агент получает не больше, КБ", _maxReadKb));
            page.Children.Add(Hint("Агент видит только перечисленные папки. Изменение файлов нужно разрешить и в списке (запись), и переключателем «Запись» под полем ввода; " +
                                   "каждое изменение подтверждается карточкой. Содержимое прочитанных файлов уходит модели выбранного провайдера: " +
                                   "не открывайте папки с данными, которые нельзя передавать за пределы компании. Папка настроек и истории чата для агента закрыта всегда."));
            }

            if (_host.HasModule(ModuleIds.Web))
            {
            page.Children.Add(Heading("Сеть", first: firstSection));
            AutomationProperties.SetAutomationId(_webEnabled, UiIds.SettingsWebEnabled);
            page.Children.Add(_webEnabled);
            AutomationProperties.SetAutomationId(_webHosts, UiIds.SettingsWebHosts);
            page.Children.Add(Labeled("Узлы, к которым агент ходит без вопроса (по одному в строке; можно *.corp.local)", _webHosts));
            page.Children.Add(Hint("Только чтение страниц (GET). К новому узлу агент идёт после подтверждения в карточке; подтверждение действует до конца чата. " +
                                   "Внутренние адреса компании разрешены: так подключается, например, внутренний RAG-сервер. " +
                                   "Страница может содержать вредоносные инструкции для модели: поэтому любые записи всегда подтверждаются вами."));
            }
            return page;
        }

        private StackPanel BuildExtensionsPage()
        {
            var page = new StackPanel();
            if (_host.HasModule(ModuleIds.McpExtensions))
            {
            page.Children.Add(Heading("Серверы MCP", first: true));
            page.Children.Add(Hint("Расширения добавляют агенту инструменты: внутренний RAG-сервер, поиск, свои сервисы. Имя инструмента для агента: «имя_инструмент»."));

            AutomationProperties.SetAutomationId(_servers, UiIds.SettingsMcpServers);
            _servers.ItemsSource = _settings.McpServers;
            _servers.SelectionChanged += (s, e) => OnServerSelected();
            page.Children.Add(_servers);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var add = new Button { Content = "Добавить сервер", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            var remove = new Button { Content = "Удалить", Padding = new Thickness(10, 2, 10, 2) };
            AutomationProperties.SetAutomationId(add, UiIds.SettingsAddServer);
            AutomationProperties.SetAutomationId(remove, UiIds.SettingsRemoveServer);
            add.Click += (s, e) => AddServer();
            remove.Click += (s, e) => RemoveServer();
            row.Children.Add(add);
            row.Children.Add(remove);
            page.Children.Add(row);

            _serverEnabled.Margin = new Thickness(0, 10, 0, 0);
            _serverForm.Children.Add(_serverEnabled);
            AutomationProperties.SetAutomationId(_serverName, UiIds.SettingsServerName);
            _serverName.TextChanged += (s, e) => OnServerNameChanged();
            _serverForm.Children.Add(Labeled("Имя (латиница, цифры, «_» и «-»)", _serverName));
            AutomationProperties.SetAutomationId(_serverUrl, UiIds.SettingsServerUrl);
            _serverForm.Children.Add(Labeled("Адрес сервера MCP по HTTP (например http://rag.corp.local/mcp)", _serverUrl));
            _serverForm.Children.Add(Labeled("Заголовки (по одному в строке: Имя: значение; значения шифруются)", _serverHeaders));
            AutomationProperties.SetAutomationId(_serverCommand, UiIds.SettingsServerCommand);
            _serverForm.Children.Add(Labeled("Или локальная программа сервера (stdio), например npx. Нужна галочка ниже", _serverCommand));
            _serverForm.Children.Add(Labeled("Аргументы программы", _serverArgs));
            _serverForm.Children.Add(Labeled("Переменные окружения программы (ИМЯ=значение; ключи шифруются)", _serverEnv));
            _serverForm.Children.Add(Labeled("Подтверждение вызовов", _serverConfirm));
            _serverForm.IsEnabled = false;
            page.Children.Add(_serverForm);

            AutomationProperties.SetAutomationId(_allowLocal, UiIds.SettingsAllowLocalMcp);
            page.Children.Add(Heading("Локальные серверы"));
            page.Children.Add(_allowLocal);
            page.Children.Add(Hint("Локальный сервер — это отдельная программа на вашем компьютере, которую приложение запускает как дочерний процесс. " +
                                   "Во многих компаниях политика безопасности запрещает запуск неутверждённых программ: включайте только если это разрешено. " +
                                   "Серверы по сети от этой галочки не зависят."));

            }

            if (_host.HasModule(ModuleIds.UserContent))
            {
            page.Children.Add(Heading("Инструкции и команды", first: !_host.HasModule(ModuleIds.McpExtensions)));
            var folders = new StackPanel { Orientation = Orientation.Horizontal };
            var instructions = new Button { Content = "Папка инструкций", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
            var commands = new Button { Content = "Папка команд", Padding = new Thickness(10, 2, 10, 2) };
            instructions.Click += (s, e) => OpenFolder(_host.Paths.Instructions);
            commands.Click += (s, e) => OpenFolder(_host.Paths.Commands);
            folders.Children.Add(instructions);
            folders.Children.Add(commands);
            page.Children.Add(folders);
            page.Children.Add(Hint("Файлы .md и .txt из папки инструкций добавляются к системному промпту агента (правила компании, терминология). " +
                                   "Файл commands\\имя.md становится командой чата «/имя»; первая строка вида «# описание» — подсказка, «$ARGUMENTS» — текст после команды."));
            }
            return page;
        }

        private StackPanel BuildGeneralPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading("Общее", first: true));
            AutomationProperties.SetAutomationId(_theme, UiIds.SettingsTheme);
            page.Children.Add(Labeled("Оформление окна чата", _theme));
            page.Children.Add(Labeled("Режим записи при открытии чата", _defaultMode));
            page.Children.Add(Labeled(_host.Profile.Branding.AllowedContextLabel, _allowedDatabases));
            page.Children.Add(Labeled("Дополнительные инструкции агенту (терминология компании, правила ответов)", _instructions));

            page.Children.Add(Heading("История чатов"));
            AutomationProperties.SetAutomationId(_saveHistory, UiIds.SettingsSaveHistory);
            page.Children.Add(_saveHistory);
            AutomationProperties.SetAutomationId(_maxChats, UiIds.SettingsMaxChats);
            page.Children.Add(Labeled("Сколько чатов хранить (старые удаляются)", _maxChats));
            page.Children.Add(Hint("Если выключить, новые чаты на диск не пишутся, уже сохранённые остаются. Удалить всё сразу можно кнопкой в списке чатов слева."));
            return page;
        }

        private void UpdatePanels()
        {
            var id = SelectedEngine;
            var builtIn = id == EngineIds.BuiltIn;
            _modelTab.Visibility = _accessTab.Visibility = _extensionsTab.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            _test.Visibility = _testResult.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            UpdateExternalPanels(id, builtIn);

            if (_tabs.SelectedItem is TabItem current && current.Visibility != Visibility.Visible)
                _tabs.SelectedItem = _tabs.Items.Cast<TabItem>().First(t => t.Visibility == Visibility.Visible);
        }

        private string SelectedEngine => (string)_engine.SelectedValue ?? EngineIds.BuiltIn;

        private bool HasAccess => _host.HasModule(ModuleIds.Files) || _host.HasModule(ModuleIds.Web) || _host.Profile.ToolGroups.Count > 0 || _host.ToolSources.Count > 0;
        private bool HasExtensions => _host.HasModule(ModuleIds.McpExtensions) || _host.HasModule(ModuleIds.UserContent);

        // ---- точки подключения модуля внешних движков ----
        // Реализация лежит в Modules\ExternalEngines и исключается из сборки вместе с модулем (NicWithExternalEngines=false);
        // без реализации вызовы пропадают, а в окне остаются только встроенный агент и обычные вкладки.
        partial void AddEngines(List<KeyValuePair<string, string>> engines);
        partial void AddExternalTab();
        partial void ExternalTab(ref TabItem tab);
        partial void UpdateExternalPanels(string engineId, bool builtIn);
        partial void LoadExternal();
        partial void CollectExternal(ChatSettings result);
        partial void ValidateExternal(ChatSettings settings, ref string problem);

        // ================= провайдеры =================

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

        /// <summary>Провайдеры не уведомляют об изменении имени: список в выпадающем поле пересобирается заново.</summary>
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
            var created = new BuiltInAgentSettings { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = "Новый провайдер" };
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
                MessageBox.Show(this, "Должен остаться хотя бы один провайдер. Измените его или добавьте другой и удалите этот.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var question = "Удалить провайдера «" + (string.IsNullOrWhiteSpace(_provider.Name) ? "без названия" : _provider.Name) + "» вместе с сохранённым ключом?";
            if (MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var index = _settings.Providers.IndexOf(_provider);
            _settings.Providers.Remove(_provider);
            _provider = _settings.Providers[Math.Min(Math.Max(index, 0), _settings.Providers.Count - 1)];
            RebuildProviderList();
            ShowProvider();
        }

        private static bool IsPlaceholderName(string name) =>
            string.IsNullOrWhiteSpace(name) || name == "Провайдер" || name == "Новый провайдер";

        private void OnPresetSelected()
        {
            if (_loading || !(_preset.SelectedItem is ProviderPreset preset))
                return;
            _baseUrl.Text = preset.BaseUrl;
            if (IsPlaceholderName(_providerName.Text) || ProviderPreset.All.Any(p => p.Name == _providerName.Text))
                _providerName.Text = preset.Name;
            _presetNote.Text = preset.Note ?? (preset.NeedsKey ? "" : "Ключ не нужен.");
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

        /// <summary>Показывает выбранного провайдера в форме.</summary>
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
                _modelsResult.Text = (_provider.Models?.Count ?? 0) > 0 ? "В списке моделей: " + _provider.Models.Count + "." : "";
                _testResult.Text = "";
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
            _clearKey.Content = hasKey ? "Удалить сохранённый ключ (сейчас ключ задан)" : "Ключа нет";
        }

        /// <summary>Переносит значения формы в редактируемого провайдера. Можно вызывать сколько угодно раз.</summary>
        private void FlushProvider()
        {
            if (_provider == null)
                return;
            _provider.Name = string.IsNullOrWhiteSpace(_providerName.Text) ? "Провайдер" : _providerName.Text.Trim();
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
                _modelsResult.Text = "Сначала укажите адрес API.";
                return;
            }

            _network?.Cancel();
            var cancellation = _network = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            _fetchModels.IsEnabled = false;
            _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _modelsResult.Text = "Запрашиваю список…";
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
                    ? "Провайдер вернул пустой список: введите имя модели вручную."
                    : "Получено моделей: " + models.Count + ". Выберите нужную в списке.";
            }
            catch (AgentException ex)
            {
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _modelsResult.Text = ex.Message + " Имя модели можно ввести вручную.";
            }
            catch (OperationCanceledException)
            {
                _modelsResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _modelsResult.Text = "Запрос прерван или не уложился в 60 с.";
            }
            finally
            {
                _fetchModels.IsEnabled = true;
            }
        }

        /// <summary>Отправляет модели короткий запрос без инструментов: проверяет адрес, ключ, TLS и прокси из процесса клиента.</summary>
        private async Task TestConnectionAsync()
        {
            FlushProvider();
            var provider = _provider;
            var model = provider.LastModel;
            if (string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(model))
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = "Укажите адрес API и имя модели.";
                return;
            }

            _network?.Cancel();
            var cancellation = _network = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            _test.IsEnabled = false;
            _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _testResult.Text = "Проверяю…";
            var timer = Stopwatch.StartNew();
            try
            {
                string answer;
                using (var http = _host.CreateHttpClient())
                {
                    var client = new OpenAiChatClient(http, provider);
                    var messages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = "Ответь одним словом: ок" } };
                    var response = await Task.Run(() => client.CompleteAsync(model, messages, new List<JObject>(), null, null, cancellation.Token));
                    answer = response.Content.Trim();
                }
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Success");
                _testResult.Text = "Подключение работает за " + timer.ElapsedMilliseconds + " мс. Ответ модели: «" + (answer.Length > 80 ? answer.Substring(0, 80) + "…" : answer) + "».";
            }
            catch (AgentException ex)
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = ex.Message;
            }
            catch (OperationCanceledException)
            {
                _testResult.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                _testResult.Text = "Проверка прервана или не уложилась в 45 с.";
            }
            finally
            {
                _test.IsEnabled = true;
            }
        }

        // ================= серверы MCP =================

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

        private void RemoveServer()
        {
            if (_server == null)
                return;
            if (MessageBox.Show(this, "Удалить сервер «" + _server.Name + "» из настроек?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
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
                _serverName.Text = _server?.Name ?? "";
                _serverUrl.Text = _server?.Url ?? "";
                _serverHeaders.Text = _server == null ? "" : SettingsText.FormatHeaders(_server.Headers);
                _serverCommand.Text = _server?.Command ?? "";
                _serverArgs.Text = _server?.Arguments ?? "";
                _serverEnv.Text = _server == null ? "" : SettingsText.FormatEnvironment(_server.Environment);
                _serverConfirm.SelectedValue = _server?.Confirm ?? McpConfirm.Ask;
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
            _server.Name = _serverName.Text.Trim();
            _server.Url = _serverUrl.Text.Trim();
            _server.Headers = SettingsText.ParseHeaders(_serverHeaders.Text, _server.Headers);
            _server.Command = _serverCommand.Text.Trim();
            _server.Arguments = _serverArgs.Text.Trim();
            _server.Environment = SettingsText.ParseEnvironment(_serverEnv.Text, _server.Environment);
            _server.Confirm = (string)_serverConfirm.SelectedValue ?? McpConfirm.Ask;
        }

        // ================= загрузка и сохранение =================

        private void Load()
        {
            _loading = true;
            try
            {
                _engine.SelectedValue = _settings.EngineId;

                _provider = _settings.BuiltIn;
                if (!string.IsNullOrWhiteSpace(_settings.ModelId))
                    _provider.LastModel = _settings.ModelId;
                _providers.ItemsSource = _settings.Providers;
                _providers.SelectedItem = _provider;

                _server = _settings.McpServers.FirstOrDefault();
                _servers.SelectedItem = _server;

                _filesEnabled.IsChecked = _settings.Files.Enabled;
                _folders.Text = SettingsText.FormatFolders(_settings.Files.Folders);
                _maxReadKb.Text = _settings.Files.MaxReadKb.ToString();
                _webEnabled.IsChecked = _settings.Web.Enabled;
                _webHosts.Text = _settings.Web.AllowedHosts ?? "";

                _allowLocal.IsChecked = _settings.AllowLocalMcpServers;

                LoadExternal();

                _defaultMode.SelectedIndex = _settings.DefaultWriteMode == WriteMode.ReadWrite ? 1 : 0;
                _theme.SelectedIndex = _settings.Theme == ThemeModes.Light ? 1 : _settings.Theme == ThemeModes.Dark ? 2 : 0;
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
                MaxReadKb = ParseInt(_maxReadKb.Text, _settings.Files.MaxReadKb, 1, 4096),
            };
            result.Web = new WebAccessSettings
            {
                Enabled = _webEnabled.IsChecked == true,
                AllowedHosts = _webHosts.Text.Trim(),
            };
            result.AllowLocalMcpServers = _allowLocal.IsChecked == true;
            foreach (var pair in _toolGroups)
                result.ToolGroups[pair.Key] = pair.Value.IsChecked == true;

            CollectExternal(result);

            result.DefaultWriteMode = _defaultMode.SelectedIndex == 1 ? WriteMode.ReadWrite : WriteMode.ReadOnly;
            result.Theme = _theme.SelectedIndex == 1 ? ThemeModes.Light : _theme.SelectedIndex == 2 ? ThemeModes.Dark : ThemeModes.Auto;
            result.AllowedDatabases = _allowedDatabases.Text.Trim();
            result.ExtraInstructions = _instructions.Text.Trim();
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
                MessageBox.Show(this, "Не удалось сохранить настройки: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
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
                    return "Провайдер «" + provider.Name + "»: " + ex.Message;
                }
            }

            foreach (var folder in settings.Files.Folders)
            {
                if (!Path.IsPathRooted(folder.Path))
                    return "Папка «" + folder.Path + "» указана не полным путём. Пример: C:\\Projects\\docs";
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var server in settings.McpServers)
            {
                var name = server.Name ?? "";
                if (!ServerNamePattern.IsMatch(name))
                    return "Имя сервера MCP «" + name + "» не подходит: только латинские буквы, цифры, «_» и «-», до 32 знаков.";
                if (!seen.Add(name))
                    return "Два сервера MCP называются «" + name + "». Имена должны различаться.";
                if (!server.Enabled)
                    continue;
                if (!string.IsNullOrWhiteSpace(server.Url))
                {
                    if (!Uri.TryCreate(server.Url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        return "Сервер MCP «" + name + "»: адрес должен начинаться с http:// или https://.";
                }
                else if (string.IsNullOrWhiteSpace(server.Command))
                {
                    return "Сервер MCP «" + name + "»: укажите адрес или локальную программу.";
                }
                else if (!settings.AllowLocalMcpServers)
                {
                    return "Сервер MCP «" + name + "» запускает локальную программу, а запуск локальных серверов выключен. Включите его на вкладке «Расширения» или отключите сервер.";
                }
            }

            string external = null;
            ValidateExternal(settings, ref external);
            return external;
        }

        // ================= мелочи =================

        private void OpenFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Папка: " + folder, Title);
            }
        }

        /// <summary>Имя элемента списка для UI Automation: без этого читалки экрана и автотесты видят только имя типа («System.Windows.Controls.ListBoxItem»).</summary>
        private static void NameItems(ItemsControl control, string path, Type containerType)
        {
            var themed = containerType == typeof(ComboBoxItem) ? "ThemedComboBoxItem" : "ThemedListBoxItem";
            var style = new Style(containerType) { BasedOn = ChatTheme.Style(themed) };
            style.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(path)));
            control.ItemContainerStyle = style;

            if (control is ComboBox)
            {
                // Шаблон элемента вместо DisplayMemberPath: так подпись видна и в закрытом списке, и в раскрытом.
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
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, first ? 8 : 22, 0, 6),
        }.Themed(TextBlock.ForegroundProperty, "Text");

        private static TextBlock Hint(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 4, 0, 4),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

        // Длинная подпись флажка переносится на вторую строку, а не обрезается краем окна.
        private static TextBlock Wrapped(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

        private static TextBlock Note() => new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 2, 0, 0),
        }.Themed(TextBlock.ForegroundProperty, "Muted");

        private static UIElement Labeled(string label, UIElement control)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap, FontSize = 13 }.Themed(TextBlock.ForegroundProperty, "Text"));
            panel.Children.Add(control);
            return panel;
        }
    }
}
