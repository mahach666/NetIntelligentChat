using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Часть окна настроек для модуля внешних движков: вкладка «Внешний движок», выбор OpenCode, Goose и своего ACP-движка.
    /// Файл лежит в папке модуля и вместе с ним исключается из сборки (NicWithExternalEngines=false).
    /// </summary>
    internal sealed partial class SettingsWindow
    {
        private readonly TabItem _externalTab = new TabItem { Header = Loc.T("Внешний движок") };

        private readonly StackPanel _openCodePanel = new StackPanel();
        private readonly TextBox _path = new TextBox();
        private readonly TextBox _args = new TextBox();
        private readonly TextBox _env = Multiline(80);
        private readonly TextBox _overrideJson = Multiline(80);
        private readonly TextBox _externalModel = new TextBox();
        private readonly TextBlock _externalModelLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 2), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _externalModelHint = Note();
        private readonly CheckBox _askAgent = new CheckBox
        {
            Content = Wrapped(Loc.T("Двойное подтверждение: спрашивать разрешение у движка перед каждым вызовом")),
            Margin = new Thickness(0, 6, 0, 0),
        };

        private bool ExternalEnabled => _host.HasModule(ModuleIds.ExternalEngines);

        partial void AddEngines(List<KeyValuePair<string, string>> engines)
        {
            if (!ExternalEnabled)
                return;
            engines.Add(new KeyValuePair<string, string>(EngineIds.OpenCode, Loc.T("OpenCode (внешняя программа)")));
            engines.Add(new KeyValuePair<string, string>(EngineIds.Goose, Loc.T("Goose (внешняя программа)")));
            engines.Add(new KeyValuePair<string, string>(EngineIds.Custom, Loc.T("Другой ACP-движок (внешняя программа)")));
        }

        partial void AddExternalTab()
        {
            if (!ExternalEnabled)
                return;
            AutomationProperties.SetName(_askAgent, ((TextBlock)_askAgent.Content).Text);
            _externalTab.Content = Page(BuildExternalPage());
            _tabs.Items.Add(_externalTab);
        }

        partial void ExternalTab(ref TabItem tab)
        {
            if (ExternalEnabled)
                tab = _externalTab;
        }

        partial void UpdateExternalPanels(string engineId, bool builtIn)
        {
            if (!ExternalEnabled)
                return;
            _externalTab.Visibility = builtIn ? Visibility.Collapsed : Visibility.Visible;
            _openCodePanel.Visibility = engineId == EngineIds.OpenCode ? Visibility.Visible : Visibility.Collapsed;
            if (engineId == EngineIds.OpenCode)
            {
                _externalModelLabel.Text = Loc.T("Модель в виде провайдер/модель");
                _externalModelHint.Text = Loc.T("Пусто: модель по умолчанию из конфигурации OpenCode.");
            }
            else
            {
                _externalModelLabel.Text = Loc.T("Модель (идентификатор движка; пусто: по умолчанию)");
                _externalModelHint.Text = Loc.T("Для Goose: идентификатор модели провайдера. Для другого движка: как его сообщает ACP.");
            }
        }

        partial void LoadExternal()
        {
            if (!ExternalEnabled)
                return;
            _path.Text = _settings.ExecutablePath ?? "";
            _args.Text = _settings.ExtraArguments ?? "";
            _env.Text = SettingsText.FormatEnvironment(_settings.Environment);
            _overrideJson.Text = _settings.OpenCodeConfigOverride ?? "";
            _externalModel.Text = _settings.ModelId ?? "";
            _askAgent.IsChecked = _settings.AskAgentPermissions;
        }

        partial void CollectExternal(ChatSettings result)
        {
            if (!ExternalEnabled)
                return;
            if (result.EngineId != EngineIds.BuiltIn)
                result.ModelId = _externalModel.Text.Trim();
            result.ExecutablePath = _path.Text.Trim();
            result.ExtraArguments = _args.Text.Trim();
            result.Environment = SettingsText.ParseEnvironment(_env.Text, _settings.Environment);
            result.OpenCodeConfigOverride = _overrideJson.Text.Trim();
            result.AskAgentPermissions = _askAgent.IsChecked == true;
        }

        partial void ValidateExternal(ChatSettings settings, ref string problem)
        {
            if (problem != null || string.IsNullOrWhiteSpace(settings.OpenCodeConfigOverride))
                return;
            try
            {
                JObject.Parse(settings.OpenCodeConfigOverride);
            }
            catch (Newtonsoft.Json.JsonException ex)
            {
                problem = Loc.F("Наложение конфигурации OpenCode — некорректный JSON: {0}", ex.Message);
            }
        }

        private StackPanel BuildExternalPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading(Loc.T("Внешний движок"), first: true));

            var pathRow = new DockPanel();
            var browse = new Button { Content = Loc.T("Обзор…"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Click += (s, e) => BrowseForExecutable();
            pathRow.Children.Add(browse);
            pathRow.Children.Add(_path);
            page.Children.Add(Labeled(Loc.T("Путь к программе (пусто: искать в PATH и привычных папках)"), pathRow));
            page.Children.Add(Labeled(Loc.T("Дополнительные аргументы (для «другого движка» — вся команда после пути, например acp)"), _args));

            var modelPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            AutomationProperties.SetAutomationId(_externalModel, UiIds.SettingsModel);
            modelPanel.Children.Add(_externalModelLabel);
            modelPanel.Children.Add(_externalModel);
            modelPanel.Children.Add(_externalModelHint);
            page.Children.Add(modelPanel);

            page.Children.Add(Labeled(Loc.T("Переменные окружения для движка (по одной в строке: ИМЯ=значение; ключи шифруются)"), _env));
            page.Children.Add(_askAgent);
            page.Children.Add(Hint(Loc.T("Спрашивает сам движок, помимо карточки подтверждения в окне чата. Запись подтверждается карточкой в любом случае.")));

            _openCodePanel.Children.Add(Labeled(Loc.T("Наложение на конфигурацию OpenCode (JSON, для своих провайдеров и адресов шлюза)"), _overrideJson));
            page.Children.Add(_openCodePanel);
            page.Children.Add(Hint(Loc.T("Внешний движок запускается как дочерний процесс приложения. Он изолирован: свой каталог конфигурации и данных, оболочка и файлы запрещены, доступны только инструменты приложения. Файлы, сеть и расширения MCP относятся к встроенному агенту.")));
            return page;
        }

        private void BrowseForExecutable()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Программа движка"), Filter = Loc.T("Программы (*.exe;*.cmd)|*.exe;*.cmd|Все файлы|*.*"), CheckFileExists = true };
            if (dialog.ShowDialog(this) == true)
                _path.Text = dialog.FileName;
        }
    }
}
