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
    /// A part of the settings window for the External engines module: the "External engine" tab, the choice of OpenCode, Goose and your own ACP engine.
    /// The file lies in the module's folder and is excluded from the build together with it (NicWithExternalEngines=false).
    /// </summary>
    internal sealed partial class SettingsWindow
    {
        private readonly TabItem _externalTab = new TabItem { Header = Loc.T("External engine") };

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
            Content = Wrapped(Loc.T("Double confirmation: ask the engine for permission before every call")),
            Margin = new Thickness(0, 6, 0, 0),
        };

        private bool ExternalEnabled => _host.HasModule(ModuleIds.ExternalEngines);

        partial void AddEngines(List<KeyValuePair<string, string>> engines)
        {
            if (!ExternalEnabled)
                return;
            engines.Add(new KeyValuePair<string, string>(EngineIds.OpenCode, Loc.T("OpenCode (external program)")));
            engines.Add(new KeyValuePair<string, string>(EngineIds.Goose, Loc.T("Goose (external program)")));
            engines.Add(new KeyValuePair<string, string>(EngineIds.Custom, Loc.T("Another ACP engine (external program)")));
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
                _externalModelLabel.Text = Loc.T("Model as provider/model");
                _externalModelHint.Text = Loc.T("Empty: the default model from the OpenCode configuration.");
            }
            else
            {
                _externalModelLabel.Text = Loc.T("Model (engine identifier; empty: default)");
                _externalModelHint.Text = Loc.T("For Goose: the provider's model identifier. For another engine: as it reports over ACP.");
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
                problem = Loc.F("OpenCode configuration overlay is not valid JSON: {0}", ex.Message);
            }
        }

        private StackPanel BuildExternalPage()
        {
            var page = new StackPanel();
            page.Children.Add(Heading(Loc.T("External engine"), first: true));

            var pathRow = new DockPanel();
            var browse = new Button { Content = Loc.T("Browse…"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Click += (s, e) => BrowseForExecutable();
            pathRow.Children.Add(browse);
            pathRow.Children.Add(_path);
            page.Children.Add(Labeled(Loc.T("Path to the program (empty: look in PATH and the usual folders)"), pathRow));
            page.Children.Add(Labeled(Loc.T("Extra arguments (for “another engine” the whole command after the path, for example acp)"), _args));

            var modelPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            AutomationProperties.SetAutomationId(_externalModel, UiIds.SettingsModel);
            modelPanel.Children.Add(_externalModelLabel);
            modelPanel.Children.Add(_externalModel);
            modelPanel.Children.Add(_externalModelHint);
            page.Children.Add(modelPanel);

            page.Children.Add(Labeled(Loc.T("Environment variables for the engine (one per line: NAME=value; keys are encrypted)"), _env));
            page.Children.Add(_askAgent);
            page.Children.Add(Hint(Loc.T("The engine asks by itself, in addition to the confirmation card in the chat window. Writes are confirmed with a card in any case.")));

            _openCodePanel.Children.Add(Labeled(Loc.T("Overlay on the OpenCode configuration (JSON, for your own providers and gateway addresses)"), _overrideJson));
            page.Children.Add(_openCodePanel);
            page.Children.Add(Hint(Loc.T("An external engine runs as a child process of the application. It is isolated: its own configuration and data folder, no shell and no files; only the application's tools are available. Files, network and MCP extensions belong to the built-in agent.")));
            return page;
        }

        private void BrowseForExecutable()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Engine program"), Filter = Loc.T("Programs (*.exe;*.cmd)|*.exe;*.cmd|All files|*.*"), CheckFileExists = true };
            if (dialog.ShowDialog(this) == true)
                _path.Text = dialog.FileName;
        }
    }
}
