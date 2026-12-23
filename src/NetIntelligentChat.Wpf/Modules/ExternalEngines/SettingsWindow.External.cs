using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Modules;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Settings window part of the external engines module: the "External engine" tab for OpenCode, Goose, the command-line agents of the catalog
    /// (Claude, Codex, Gemini, Copilot, ...) and any other ACP engine. For catalog agents it shows whether the program is installed, how to sign in,
    /// and has the Check and Sign in buttons. The file lives in the module's folder and is left out of the build with it (NicWithExternalEngines=false).
    /// </summary>
    public sealed partial class SettingsWindow
    {
        private static readonly TimeSpan SignInTerminalTimeout = TimeSpan.FromMinutes(10);

        private readonly TabItem _externalTab = new TabItem { Header = Loc.T("External engine") };

        private readonly TextBlock _externalHeading = Heading("", first: true); // the name of the program: "External engine" is on the tab already
        // Where the program is and how it is started: needed when it was not found or was set up by hand, otherwise folded away.
        private readonly Expander _launchPanel = new Expander { Header = Loc.T("Program: path, arguments, environment variables"), Margin = new Thickness(0, 18, 0, 0) };
        private readonly StackPanel _openCodePanel = new StackPanel();
        private readonly TextBox _path = new TextBox();
        private readonly TextBox _args = new TextBox();
        private readonly TextBox _env = Multiline(80);
        private readonly TextBox _overrideJson = Multiline(80);
        // The model of the external program: an editable list. The list holds what the program offered when it was asked (remembered between runs),
        // the field still takes any identifier typed by hand.
        private readonly ComboBox _externalModel = new ComboBox { IsEditable = true };
        private readonly TextBlock _externalModelLabel = Label("");
        private readonly TextBlock _externalModelHint = Note();
        private readonly CheckBox _askAgent = new CheckBox
        {
            Content = Wrapped(Loc.T("Double confirmation: ask the engine for permission before every call")),
            Margin = new Thickness(0, 14, 0, 0),
        };
        private readonly TextBlock _askAgentHint = Indented(Hint(Loc.T("The engine asks by itself, in addition to the confirmation card in the chat window. Writes are confirmed with a card in any case.")));

        // command-line agents of the catalog
        private readonly StackPanel _cliPanel = new StackPanel();
        private readonly TextBlock _cliStatus = Note();
        private readonly TextBlock _cliGuide = Hint("");
        private readonly TextBlock _cliProblems = Note();
        private readonly Button _cliCheck = new Button { Content = Loc.T("Check the program"), Margin = new Thickness(0, 0, 8, 0) };
        private readonly Button _cliSignIn = new Button { Content = Loc.T("Sign in"), Margin = new Thickness(0, 0, 8, 0) };
        private readonly Button _cliInstall = new Button { Content = Loc.T("Install") };
        private readonly TextBlock _cliResult = Note();
        private readonly TextBlock _cliWarning = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

        // OpenCode and Goose: not in the catalog, but the chat can install them too (release archives from the vendors)
        private readonly StackPanel _programPanel = new StackPanel();
        private readonly TextBlock _programStatus = Note();
        private readonly Button _programInstall = new Button { Content = Loc.T("Install"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        private readonly TextBlock _programResult = Note();
        private readonly CheckBox _allowRunners = new CheckBox
        {
            Content = Wrapped(Loc.T("If the program is not installed, run it through npx")),
            Margin = new Thickness(0, 14, 0, 0),
        };
        private readonly StackPanel _runnersPanel = new StackPanel();
        private readonly StackPanel _isolationPanel = new StackPanel();
        private readonly StackPanel _cliSafetyPanel = new StackPanel();
        private readonly TextBlock _cliSafety = Hint("", 18); // what the chosen program can reach

        // The engine fields of the window show one engine at a time; the draft keeps what was typed for the others until Save.
        private ChatSettings _engineDraft = new ChatSettings();
        private string _shownEngine = EngineIds.BuiltIn;
        private CancellationTokenSource _cliWork;
        private bool _signInRunning;
        private bool _cliBusy;
        private bool _fillingModels;
        private bool _programFound = true;
        private bool _launchShown;

        /// <summary>The provider the models of the Goose list were asked for (they are offered as provider/model); a list for another provider is asked again.</summary>
        private string _gooseListProvider = "";

        /// <summary>Which programs were on this computer at the last look. Kept between openings of the window; null: not looked yet.</summary>
        private static volatile IReadOnlyDictionary<string, EnginePresence> _present;

        private bool ExternalEnabled => _host.HasModule(ModuleIds.ExternalEngines);

        private CliEngine CurrentCli => CliCatalog.Find(CliCatalog.Current, _shownEngine);

        partial void AddEngines(List<KeyValuePair<string, string>> engines)
        {
            if (!ExternalEnabled)
                return;
            CliCatalog.Reload(_host.Paths); // the file engines.json may have been edited since the chat started
            Loaded += async (s, e) => await LookForProgramsAsync();
            FillEngines(engines);
        }

        /// <summary>The programs on this computer come first, then the ones that have to be installed; within each part the order of the catalog stays.</summary>
        private void FillEngines(List<KeyValuePair<string, string>> engines)
        {
            var present = _present;
            EnginePresence Of(string id) => present != null && present.TryGetValue(id, out var presence) ? presence : EnginePresence.Missing;
            var names = new[] { EngineIds.OpenCode, EngineIds.Goose }.Select(id => new KeyValuePair<string, string>(id, EngineIds.DisplayName(id)))
                .Concat(CliCatalog.Current.Select(cli => new KeyValuePair<string, string>(cli.Id, cli.Name)));
            foreach (var engine in names.OrderByDescending(e => Of(e.Key)))
                engines.Add(new KeyValuePair<string, string>(engine.Key, present == null ? Loc.F("{0} (external program)", engine.Value) : Mark(engine.Value, Of(engine.Key))));
            engines.Add(new KeyValuePair<string, string>(EngineIds.Custom, Loc.T("Another ACP engine (external program)")));

            // a saved engine that is no longer in the list (its entry was removed from engines.json) stays selectable instead of silently switching to the built-in agent
            var saved = _settings.EngineId;
            if (!string.IsNullOrEmpty(saved) && saved != EngineIds.BuiltIn && engines.All(e => e.Key != saved))
                engines.Add(new KeyValuePair<string, string>(saved, Loc.F("{0} (external program)", EngineIds.DisplayName(saved))));
        }

        private static string Mark(string name, EnginePresence presence)
        {
            switch (presence)
            {
                case EnginePresence.Installed: return Loc.F("{0} (installed)", name);
                case EnginePresence.NeedsAdapter: return Loc.F("{0} (installed, needs an adapter)", name);
                default: return Loc.F("{0} (not installed)", name);
            }
        }

        /// <summary>Looks which programs are on this computer and marks them in the list. The chosen engine stays chosen.</summary>
        private async Task LookForProgramsAsync()
        {
            var settings = _engineDraft.Clone();
            _present = await Task.Run(() => EngineContexts.Look(settings, _host.Paths, _host.Profile));
            var engines = new List<KeyValuePair<string, string>> { ((IEnumerable<KeyValuePair<string, string>>)_engine.ItemsSource).First() };
            FillEngines(engines);
            var chosen = _engine.SelectedValue;
            var loading = _loading;
            _loading = true; // the list is replaced, the choice is not
            try
            {
                _engine.ItemsSource = engines;
                _engine.SelectedValue = chosen;
            }
            finally
            {
                _loading = loading;
            }
            UpdateCliStatus();
        }

        partial void AddExternalTab()
        {
            if (!ExternalEnabled)
                return;
            AutomationProperties.SetName(_askAgent, ((TextBlock)_askAgent.Content).Text);
            AutomationProperties.SetName(_allowRunners, ((TextBlock)_allowRunners.Content).Text);
            _externalTab.Content = Page(BuildExternalPage());
            _tabs.Items.Add(_externalTab);
            Closed += (s, e) => _cliWork?.Cancel();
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
            var another = engineId != _shownEngine || !_launchShown;
            ShowEngineFields(engineId);

            var cli = CurrentCli;
            _externalHeading.Text = cli?.Name ?? (engineId == EngineIds.Custom ? Loc.T("External engine") : EngineIds.DisplayName(engineId));
            _externalTab.Visibility = builtIn ? Visibility.Collapsed : Visibility.Visible;
            _openCodePanel.Visibility = engineId == EngineIds.OpenCode ? Visibility.Visible : Visibility.Collapsed;
            _cliPanel.Visibility = cli != null ? Visibility.Visible : Visibility.Collapsed;
            _programPanel.Visibility = EngineInstaller.CanInstall(engineId) && cli == null ? Visibility.Visible : Visibility.Collapsed;
            _runnersPanel.Visibility = _cliSafetyPanel.Visibility = cli != null ? Visibility.Visible : Visibility.Collapsed;
            _isolationPanel.Visibility = cli != null ? Visibility.Collapsed : Visibility.Visible;
            var confined = cli == null || cli.Protocol == EngineProtocol.ClaudeStream;
            _askAgent.Visibility = _askAgentHint.Visibility = confined ? Visibility.Visible : Visibility.Collapsed; // the other catalog programs always ask: they are not restricted by us
            _cliSafety.Text = confined
                ? Loc.T("This program runs as a child process with your own account. For the chat it is started without its own tools, settings and extensions: it can neither open files nor run commands, only the application's tools are available to it. Its sign-in stays inside the program: the chat never sees your password or token. Files, network and MCP extensions of the chat belong to the built-in agent.")
                : Loc.T("This program runs as a child process with your own account and settings; it is not isolated like OpenCode or Goose. Everything it wants to do with your files, commands or network is shown as a confirmation card in the chat window. Its sign-in stays inside the program: the chat never sees your password or token. Files, network and MCP extensions of the chat belong to the built-in agent.");

            _externalModelHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); // a line of the last model request is gone with the engine
            if (engineId == EngineIds.OpenCode)
            {
                _externalModelLabel.Text = Loc.T("Model as provider/model");
                _externalModelHint.Text = Loc.T("Empty: the default model from the OpenCode configuration.");
            }
            else if (cli != null)
            {
                _externalModelLabel.Text = Loc.T("Model (engine identifier; empty: default)");
                _externalModelHint.Text = Loc.T("Open the list to see the models the program offers, or type an identifier. Empty: the program's default model.");
            }
            else
            {
                _externalModelLabel.Text = Loc.T("Model (engine identifier; empty: default)");
                _externalModelHint.Text = Loc.T("For Goose: the provider's model identifier. For another engine: as it reports over ACP.");
            }

            if (cli != null)
                ShowCliGuide(cli);
            UpdateProgramStatus();
            if (another && !builtIn)
            {
                // The start of the program is unfolded when there is something to do or to see in it, and only when an engine is shown: it must not move while the user types.
                _launchShown = true;
                _launchPanel.IsExpanded = engineId == EngineIds.Custom || !_programFound || _path.Text.Length > 0 || _args.Text.Length > 0 || _env.Text.Length > 0;
            }
        }

        partial void LoadExternal()
        {
            if (!ExternalEnabled)
                return;
            _engineDraft = _settings.Clone();
            _shownEngine = _settings.EngineId ?? EngineIds.BuiltIn;
            ReadFields(_settings);
            FillModels(EngineModelCache.Load(_host.Paths, _shownEngine));
            _overrideJson.Text = _settings.OpenCodeConfigOverride ?? "";
            _askAgent.IsChecked = _settings.AskAgentPermissions;
            _allowRunners.IsChecked = _settings.AllowPackageRunners;
        }

        partial void CollectExternal(ChatSettings result)
        {
            if (!ExternalEnabled)
                return;
            if (_shownEngine != EngineIds.BuiltIn)
            {
                WriteFields(_engineDraft);
                _engineDraft.RememberEngine();
            }

            var remembered = _engineDraft.Clone().EngineSettings ?? new Dictionary<string, EngineUserSettings>();
            result.EngineSettings = remembered.Where(p => p.Value != null && !p.Value.IsEmpty).ToDictionary(p => p.Key, p => p.Value);
            if (result.EngineId != EngineIds.BuiltIn)
            {
                // the flat fields always hold the values of the selected engine
                var values = result.EngineValues(result.EngineId);
                result.ExecutablePath = values.ExecutablePath;
                result.ExtraArguments = values.ExtraArguments;
                result.ModelId = values.ModelId;
                result.EffortId = values.EffortId;
                result.Environment = values.Environment ?? new List<EnvVarSetting>();
            }

            result.AllowPackageRunners = _allowRunners.IsChecked == true;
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

        // ---- fields of the shown engine ----

        private void ReadFields(ChatSettings settings)
        {
            _path.Text = settings.ExecutablePath ?? "";
            _args.Text = settings.ExtraArguments ?? "";
            _env.Text = SettingsText.FormatEnvironment(settings.Environment);
            _externalModel.Text = settings.ModelId ?? "";
        }

        private void WriteFields(ChatSettings settings)
        {
            settings.ExecutablePath = _path.Text.Trim();
            settings.ExtraArguments = _args.Text.Trim();
            settings.Environment = SettingsText.ParseEnvironment(_env.Text, settings.Environment);
            settings.ModelId = _externalModel.Text.Trim();
        }

        /// <summary>Another engine was chosen in the list: keep what was typed for the old one and show the saved values of the new one.</summary>
        private void ShowEngineFields(string engineId)
        {
            if (engineId == _shownEngine)
                return;
            _cliWork?.Cancel();
            _cliWork = null; // a check or sign-in of the old engine must not write into the new engine's page
            SetCliBusy(false, signIn: false);
            if (_shownEngine != EngineIds.BuiltIn)
                WriteFields(_engineDraft);
            _engineDraft.ActivateEngine(engineId);
            _shownEngine = engineId;
            if (engineId != EngineIds.BuiltIn)
                ReadFields(_engineDraft);
            _cliResult.Text = "";
            ShowCliWarning("");
            _programResult.Text = "";
            FillModels(EngineModelCache.Load(_host.Paths, engineId));
        }

        // ---- page ----

        private StackPanel BuildExternalPage()
        {
            var page = new StackPanel();
            page.Children.Add(_externalHeading);

            BuildCliPanel();
            page.Children.Add(_cliPanel);
            BuildProgramPanel();
            page.Children.Add(_programPanel);

            var pathRow = new DockPanel();
            var browse = new Button { Content = Loc.T("Browse…"), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Click += (s, e) => BrowseForExecutable();
            pathRow.Children.Add(browse);
            pathRow.Children.Add(_path);
            _path.TextChanged += (s, e) =>
            {
                UpdateCliStatus();
                UpdateProgramStatus();
            };
            var start = new StackPanel();
            start.Children.Add(Labeled(Loc.T("Path to the program (empty: look in PATH and the usual folders)"), pathRow, _path));
            start.Children.Add(Labeled(Loc.T("Extra arguments (for “another engine” the whole command after the path, for example acp)"), _args));

            var modelPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            AutomationProperties.SetLabeledBy(_externalModel, _externalModelLabel);
            AutomationProperties.SetAutomationId(_externalModel, UiIds.SettingsModel);
            // The list shows the display name with the identifier; the field gets the identifier (it is what the program is asked for).
            TextSearch.SetTextPath(_externalModel, nameof(AcpModelChoice.Id));
            _externalModel.ItemTemplate = ModelItemTemplate();
            _externalModel.DropDownOpened += async (s, e) => await LoadModelsOnOpenAsync();
            modelPanel.Children.Add(_externalModelLabel);
            modelPanel.Children.Add(_externalModel);
            modelPanel.Children.Add(_externalModelHint);
            page.Children.Add(modelPanel);

            start.Children.Add(Labeled(Loc.T("Environment variables for the engine (one per line: NAME=value; keys are encrypted)"), _env));
            start.Children.Add(_runnersPanel);
            _launchPanel.Content = start;
            page.Children.Add(_askAgent);
            page.Children.Add(_askAgentHint);

            _openCodePanel.Children.Add(Labeled(Loc.T("Overlay on the OpenCode configuration (JSON, for your own providers and gateway addresses)"), _overrideJson));
            page.Children.Add(_openCodePanel);
            page.Children.Add(_launchPanel);

            _isolationPanel.Children.Add(Hint(Loc.T("An external engine runs as a child process of the application. It is isolated: its own configuration and data folder, no shell and no files; only the application's tools are available. Files, network and MCP extensions belong to the built-in agent."), 18));
            page.Children.Add(_isolationPanel);

            _cliSafetyPanel.Children.Add(_cliSafety);
            var own = new Button { Content = Loc.T("Add your own program…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
            own.Click += (s, e) => OpenEnginesFile();
            _cliSafetyPanel.Children.Add(own);
            _cliSafetyPanel.Children.Add(Hint(Loc.T("Other command-line agents that speak ACP can be listed in the file engines.json in the chat's data folder. The button creates it with an example. Reopen the settings after editing it.")));
            page.Children.Add(_cliSafetyPanel);
            return page;
        }

        private void BuildCliPanel()
        {
            AutomationProperties.SetAutomationId(_cliCheck, UiIds.SettingsEngineCheck);
            AutomationProperties.SetAutomationId(_cliSignIn, UiIds.SettingsEngineSignIn);
            AutomationProperties.SetAutomationId(_cliInstall, UiIds.SettingsEngineInstall);
            AutomationProperties.SetAutomationId(_allowRunners, UiIds.SettingsAllowRunners);
            _cliCheck.Click += async (s, e) => await CheckEngineAsync();
            _cliSignIn.Click += async (s, e) => await SignInEngineAsync();
            _cliInstall.Click += async (s, e) => await InstallEngineAsync();
            _allowRunners.Click += (s, e) => UpdateCliStatus();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(_cliCheck);
            buttons.Children.Add(_cliSignIn);
            buttons.Children.Add(_cliInstall);

            _cliPanel.Children.Add(_cliStatus);
            _cliPanel.Children.Add(_cliGuide);
            _cliPanel.Children.Add(buttons);
            _cliPanel.Children.Add(_cliResult);
            _cliWarning.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            _cliPanel.Children.Add(_cliWarning);
            _runnersPanel.Children.Add(_allowRunners);
            _runnersPanel.Children.Add(Indented(Hint(Loc.T("Off by default: running through npx downloads the program from the npm registry and runs it, which many companies do not allow."))));
            _cliPanel.Children.Add(_cliProblems);
        }

        private void BuildProgramPanel()
        {
            AutomationProperties.SetAutomationId(_programInstall, UiIds.SettingsEngineInstall);
            _programInstall.Click += async (s, e) => await InstallProgramAsync();
            _programPanel.Children.Add(_programStatus);
            _programPanel.Children.Add(_programInstall);
            _programPanel.Children.Add(_programResult);
        }

        /// <summary>Whether OpenCode or Goose is found, and the Install button that downloads it from the vendor's release.</summary>
        private void UpdateProgramStatus()
        {
            var id = _shownEngine;
            if (!ExternalEnabled || !EngineInstaller.CanInstall(id) || CurrentCli != null)
                return;
            var typed = new ChatSettings { ExecutablePath = _path.Text.Trim() };
            var context = Context(typed);
            var found = EngineLocator.FindByNames(EngineLocator.ExecutableNames(id), typed.ExecutablePath, context.PathVariable, context.ExtraDirectories, out _);
            _programFound = found != null;
            _programStatus.SetResourceReference(TextBlock.ForegroundProperty, found == null ? "Danger" : "Success");
            _programStatus.Text = found != null
                ? Loc.F("Found: {0}", found)
                : Loc.F("{0} was not found. Press Install to download it, or set the path to it below.", EngineIds.DisplayName(id));
        }

        private void ShowProgramResult(string text, string brush)
        {
            _programResult.SetResourceReference(TextBlock.ForegroundProperty, brush);
            _programResult.Text = text;
        }

        /// <summary>How to sign in and what applies; how to install is shown only while the program is missing.</summary>
        private void FillCliGuide(CliEngine cli)
        {
            var lines = new List<string>();
            if (!_programFound && !string.IsNullOrWhiteSpace(cli.InstallHint))
                lines.Add(Loc.F("Install: {0}", Loc.T(cli.InstallHint)));
            if (!string.IsNullOrWhiteSpace(cli.SignInHint))
                lines.Add(Loc.F("Sign in: {0}", Loc.T(cli.SignInHint)));
            if (!string.IsNullOrWhiteSpace(cli.Terms))
                lines.Add(Loc.F("Terms: {0}", Loc.T(cli.Terms)));
            if (cli.ApiKeyVariables != null && cli.ApiKeyVariables.Length > 0)
                lines.Add(Loc.F("Variables for an API key: {0}", string.Join(", ", cli.ApiKeyVariables)));
            if (!string.IsNullOrWhiteSpace(cli.HomePage))
                lines.Add(Loc.F("More: {0}", cli.HomePage));
            _cliGuide.Text = string.Join("\n", lines);
            _cliGuide.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowCliGuide(CliEngine cli)
        {
            var problems = CliCatalog.Problems;
            _cliProblems.Visibility = problems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _cliProblems.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            _cliProblems.Text = problems.Count == 0 ? "" : Loc.T("Problems in engines.json (these entries are skipped):") + "\n" + string.Join("\n", problems);
            UpdateCliStatus();
        }

        private void UpdateCliStatus()
        {
            var cli = CurrentCli;
            if (!ExternalEnabled || cli == null)
                return;
            var typed = new ChatSettings { ExecutablePath = _path.Text.Trim(), AllowPackageRunners = _allowRunners.IsChecked == true };
            var context = Context(typed);
            var resolution = CliLauncher.Resolve(cli, typed, context.PathVariable, context.ExtraDirectories);
            var present = _present;
            var needsAdapter = resolution.Availability == CliAvailability.Missing && typed.ExecutablePath.Length == 0
                && present != null && present.TryGetValue(cli.Id, out var presence) && presence == EnginePresence.NeedsAdapter;
            _cliStatus.SetResourceReference(TextBlock.ForegroundProperty, needsAdapter ? "Warn" : resolution.Availability == CliAvailability.Missing ? "Danger" : "Success");
            _cliStatus.Text = needsAdapter
                ? Loc.F("{0} is on this computer. The chat talks to it through a small adapter: press Install to add it.", cli.Name)
                : resolution.Summary; // the install hint is in the guide right below
            _programFound = resolution.Availability != CliAvailability.Missing;
            FillCliGuide(cli);
            // the button exists for npm packages and for the programs the chat knows how to install: always for this user only, no administrator rights
            _cliInstall.Visibility = EngineInstaller.CanInstall(cli) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- check and sign in ----

        private EngineBuildContext Context(ChatSettings settings) => EngineContexts.Create(settings, _host.Paths, _host.Profile, null);

        /// <summary>The settings as typed in the window right now, for the selected engine.</summary>
        private ChatSettings TypedSettings()
        {
            var typed = _engineDraft.Clone();
            typed.EngineId = _shownEngine;
            WriteFields(typed);
            typed.AllowPackageRunners = _allowRunners.IsChecked == true;
            return typed;
        }

        private bool TryBuildLaunch(out EngineLaunch launch)
        {
            launch = null;
            try
            {
                _host.Paths.EnsureCreated();
                launch = EngineProfiles.Build(Context(TypedSettings()));
                return true;
            }
            catch (EngineConfigurationException ex)
            {
                ShowModelStatus(ex.Message, "Danger");
                return false;
            }
        }

        /// <summary>A problem the program will run into later (the check found it before it happened); empty text hides the line.</summary>
        private void ShowCliWarning(string text)
        {
            _cliWarning.Text = text ?? "";
            _cliWarning.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// A line about the program's models or about what stops the program from starting. A catalog program has the check panel for it; OpenCode, Goose and
        /// an own ACP program have none, so the line goes under the model field.
        /// </summary>
        private void ShowModelStatus(string text, string brush)
        {
            if (CurrentCli != null)
            {
                ShowCliResult(text, brush);
                return;
            }
            _externalModelHint.Text = text ?? "";
            _externalModelHint.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        private void ShowCliResult(string text, string brush)
        {
            _cliResult.SetResourceReference(TextBlock.ForegroundProperty, brush);
            _cliResult.Text = text;
        }

        private void ShowModels(EngineProbeResult result) => ShowModels(result.Models ?? new AcpModelChoice[0], remember: true);

        private void ShowModels(AcpModelChoice[] models, bool remember)
        {
            if (models.Length == 0)
                return; // a program that is signed out lists nothing: keep the list of the last time
            FillModels(models);
            if (remember)
                EngineModelCache.Save(_host.Paths, _shownEngine, models);
        }

        private static string HostVariable(string name) => Environment.GetEnvironmentVariable(name);

        /// <summary>Puts the models into the list of the model field without touching the text in it.</summary>
        private void FillModels(IEnumerable<AcpModelChoice> models)
        {
            var typed = _externalModel.Text;
            _fillingModels = true;
            try
            {
                _externalModel.ItemsSource = (models ?? new AcpModelChoice[0]).ToArray();
                _externalModel.Text = typed;
            }
            finally
            {
                _fillingModels = false;
            }
        }

        private static DataTemplate ModelItemTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(".") { Converter = ModelLine.Instance });
            return new DataTemplate { VisualTree = text };
        }

        /// <summary>"Name (id)" for the list, just the name when it is the identifier itself.</summary>
        private sealed class ModelLine : System.Windows.Data.IValueConverter
        {
            public static readonly ModelLine Instance = new ModelLine();

            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                var model = value as AcpModelChoice;
                if (model == null)
                    return "";
                return string.IsNullOrWhiteSpace(model.Name) || model.Name == model.Id ? model.Id : model.Name + " (" + model.Id + ")";
            }

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
        }

        /// <summary>The list was opened while empty: ask the program once for its models (no test message), then open the list again.</summary>
        private async Task LoadModelsOnOpenAsync()
        {
            if (_fillingModels || _cliBusy || _shownEngine == EngineIds.BuiltIn)
                return;
            var goose = _shownEngine == EngineIds.Goose;
            var provider = goose ? GooseProfile.ProviderOf(TypedSettings(), HostVariable) : "";
            if (goose && _externalModel.Items.Count > 0 && !string.Equals(provider, _gooseListProvider, StringComparison.Ordinal))
                FillModels(null); // the list is for another provider
            if (_externalModel.Items.Count > 0)
                return;
            if (!TryBuildLaunch(out var launch))
            {
                CloseModelList(); // an empty list would stay open over the line that says what is wrong
                return;
            }

            _cliWork?.Cancel();
            var cancellation = _cliWork = new CancellationTokenSource();
            SetCliBusy(true, signIn: false);
            ShowModelStatus(Loc.T("Asking the program for its models…"), "Muted");
            try
            {
                var result = await Task.Run(() => EngineProbe.RunAsync(launch, launch.WorkingDirectory, EngineProbe.DefaultTimeout, cancellation.Token));
                if (!ReferenceEquals(_cliWork, cancellation))
                    return;
                // Goose names the models without the provider, the field takes provider/model; the models of Goose depend on the provider, so they are not remembered
                var models = goose ? GooseProfile.QualifyModels(result.Models, provider) : (result.Models ?? new AcpModelChoice[0]);
                ShowModels(models, remember: !goose);
                if (goose && models.Length > 0)
                    _gooseListProvider = provider;
                if (models.Length > 0)
                {
                    ShowModelStatus(Loc.F("Models offered: {0}.", models.Length), "Success");
                    _externalModel.IsDropDownOpen = true;
                }
                else
                {
                    if (CurrentCli != null)
                        ShowProbe(result);
                    else
                        ShowModelStatus(result.Message, result.Status == EngineProbeStatus.Ready ? "Muted" : "Danger"); // OpenCode, Goose, an own program
                    CloseModelList();
                }
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_cliWork, cancellation))
                    ShowModelStatus(Loc.T("The check was interrupted."), "Danger");
                CloseModelList();
            }
            finally
            {
                if (ReferenceEquals(_cliWork, cancellation))
                    SetCliBusy(false, signIn: false);
            }
        }

        /// <summary>Closes the model list (it was opened by the user and found nothing to show).</summary>
        private void CloseModelList() => Dispatcher.BeginInvoke(new Action(() => _externalModel.IsDropDownOpen = false));

        private void SetCliBusy(bool busy, bool signIn)
        {
            _cliBusy = busy;
            _cliCheck.IsEnabled = !busy;
            _cliInstall.IsEnabled = !busy;
            _programInstall.IsEnabled = !busy;
            _signInRunning = busy && signIn;
            _cliSignIn.IsEnabled = !busy || signIn; // the sign-in button turns into Cancel while a sign-in runs
            _cliSignIn.Content = _signInRunning ? Loc.T("Cancel") : Loc.T("Sign in");
        }

        private async Task CheckEngineAsync()
        {
            if (!TryBuildLaunch(out var launch))
                return;

            _cliWork?.Cancel();
            var cancellation = _cliWork = new CancellationTokenSource();
            SetCliBusy(true, signIn: false);
            ShowCliResult(Loc.T("Checking…"), "Muted");
            ShowCliWarning("");
            try
            {
                var result = await Task.Run(() => EngineProbe.RunAsync(launch, launch.WorkingDirectory, EngineProbe.DefaultTimeout, cancellation.Token, EngineProbe.DefaultTestMessage));
                if (ReferenceEquals(_cliWork, cancellation))
                    ShowProbe(result);
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_cliWork, cancellation))
                    ShowCliResult(Loc.T("The check was interrupted."), "Danger");
            }
            finally
            {
                if (ReferenceEquals(_cliWork, cancellation))
                    SetCliBusy(false, signIn: false);
            }
        }

        private void ShowProbe(EngineProbeResult result)
        {
            ShowCliResult(result.Message, result.Status == EngineProbeStatus.Ready ? "Success" : "Danger");
            if (result.Status == EngineProbeStatus.SignInRequired)
                _cliResult.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            ShowCliWarning(result.Warning);
            ShowModels(result);
        }

        private async Task SignInEngineAsync()
        {
            if (_signInRunning)
            {
                _cliWork?.Cancel(); // the same button cancels a sign-in that is waiting
                return;
            }
            if (!TryBuildLaunch(out var launch))
                return;

            _cliWork?.Cancel();
            var cancellation = _cliWork = new CancellationTokenSource();
            bool Live() => ReferenceEquals(_cliWork, cancellation);
            SetCliBusy(true, signIn: true);
            ShowCliResult(Loc.T("Checking…"), "Muted");
            ShowCliWarning("");
            try
            {
                var probe = await Task.Run(() => EngineProbe.RunAsync(launch, launch.WorkingDirectory, EngineProbe.DefaultTimeout, cancellation.Token, EngineProbe.DefaultTestMessage));
                if (!Live())
                    return;
                if (probe.Status == EngineProbeStatus.Ready)
                {
                    ShowProbe(probe);
                    ShowCliResult(Loc.F("No sign-in needed: the program is ready. {0}", probe.Message), "Success");
                    return;
                }
                if (probe.Status == EngineProbeStatus.Failed)
                {
                    ShowProbe(probe);
                    return;
                }

                var choice = EngineSignIn.Choose(launch, probe.AuthMethods);
                if (choice.Kind == AcpAuthKind.Browser)
                {
                    ShowCliResult(Loc.F("Signing in to {0}: follow the steps in the window or browser page that the program opens.", launch.DisplayName), "Muted");
                    var signed = await Task.Run(() => EngineSignIn.RunAgentMethodAsync(launch, choice.Method, launch.WorkingDirectory, EngineSignIn.DefaultTimeout, cancellation.Token, EngineProbe.DefaultTestMessage));
                    if (Live())
                        ShowProbe(signed);
                }
                else if (choice.Kind == AcpAuthKind.Terminal)
                {
                    await SignInInConsoleAsync(launch, choice.Method, cancellation.Token, Live);
                }
                else
                {
                    var hint = CurrentCli?.SignInHint;
                    _launchPanel.IsExpanded = true; // the environment variables the message is about are in there
                    var keys = choice.Variables.Length == 0 ? "" : "\n" + Loc.F("This program signs in with a key: add {0} to the environment variables below.", string.Join(", ", choice.Variables));
                    ShowCliResult(probe.Message + keys + (string.IsNullOrWhiteSpace(hint) ? "" : "\n" + Loc.T(hint)), "Danger");
                }
            }
            catch (Exception ex) when (Live() && (ex is OperationCanceledException || ex is InvalidOperationException || ex is IOException || ex is System.ComponentModel.Win32Exception))
            {
                ShowCliResult(ex is OperationCanceledException ? Loc.T("The sign-in was interrupted.") : ex.Message, "Danger");
            }
            catch (Exception ex) when (ex is OperationCanceledException)
            {
                // the engine was switched while the sign-in was waiting: nothing to show
            }
            finally
            {
                if (Live())
                    SetCliBusy(false, signIn: false);
            }
        }

        /// <summary>
        /// Installs a catalog program for this user only: npm packages into a private prefix in the chat's data folder, the others with the vendor's own
        /// installation command. The exact command is shown first and no administrator rights are needed.
        /// </summary>
        private async Task InstallEngineAsync()
        {
            var cli = CurrentCli;
            if (cli == null)
                return;

            var context = Context(TypedSettings());
            var plan = EngineInstaller.Plan(cli, _host.Paths, context.PathVariable, context.ExtraDirectories);
            await InstallAsync(plan, cli.Name, ShowCliResult, checkAfter: true);
        }

        /// <summary>Installs OpenCode 2 or Goose: downloads the vendor's release archive, checks its checksum and unpacks the program into the chat's own folder.</summary>
        private async Task InstallProgramAsync()
        {
            var id = _shownEngine;
            if (!EngineInstaller.CanInstall(id))
                return;

            var context = Context(TypedSettings());
            var plan = EngineInstaller.PlanProgram(id, EngineIds.DisplayName(id), _host.Paths, context.PathVariable, context.ExtraDirectories);
            await InstallAsync(plan, EngineIds.DisplayName(id), ShowProgramResult, checkAfter: false);
        }

        private async Task InstallAsync(EngineInstallPlan plan, string name, Action<string, string> show, bool checkAfter)
        {
            if (!plan.Allowed)
            {
                show(plan.Reason, "Danger");
                return;
            }

            var question = Loc.F("This will install {0} for your account only, into:\n{1}\n\nThis is what will happen:\n\n{2}", name, plan.Destination ?? plan.Prefix, plan.CommandLine)
                + "\n\n" + Loc.T("Continue?");
            if (!ConfirmDialog.Ask(this, Title, question, Loc.T("Install")))
            {
                show(Loc.T("The installation was cancelled."), "Muted");
                return;
            }

            _cliWork?.Cancel();
            var cancellation = _cliWork = new CancellationTokenSource();
            bool Live() => ReferenceEquals(_cliWork, cancellation);
            SetCliBusy(true, signIn: false);
            show(Loc.T("Installing… this can take a minute or two."), "Muted");
            try
            {
                EngineInstallResult result;
                using (var http = _host.CreateHttpClient())
                    result = await Task.Run(() => EngineInstaller.RunAsync(plan, EngineInstaller.DefaultTimeout, cancellation.Token, http));
                if (!Live())
                    return;
                if (!result.Succeeded)
                {
                    show(Loc.F("The installation failed: {0}", result.Output), "Danger");
                    return;
                }

                UpdateCliStatus();
                UpdateProgramStatus();
                _ = LookForProgramsAsync();
                if (!checkAfter)
                {
                    show(Loc.F("Installed: {0}", result.Output), "Success");
                    return;
                }

                show(Loc.T("Installed. Checking the program…"), "Muted");
                if (!TryBuildLaunch(out var launch))
                    return;
                var probe = await Task.Run(() => EngineProbe.RunAsync(launch, launch.WorkingDirectory, EngineProbe.DefaultTimeout, cancellation.Token, EngineProbe.DefaultTestMessage));
                if (Live())
                    ShowProbe(probe);
            }
            catch (Exception ex) when (Live() && (ex is OperationCanceledException || ex is InvalidOperationException || ex is IOException || ex is System.ComponentModel.Win32Exception))
            {
                show(ex is OperationCanceledException ? Loc.T("The installation was cancelled.") : Loc.F("The installation failed: {0}", ex.Message), "Danger");
            }
            catch (OperationCanceledException)
            {
                // the engine was switched while the installation was running: nothing to show
            }
            finally
            {
                if (Live())
                    SetCliBusy(false, signIn: false);
            }
        }

        /// <summary>The program asked for a sign-in in a console. The user sees the exact command first; the chat does not run anything it was not shown.</summary>
        private async Task SignInInConsoleAsync(EngineLaunch launch, AcpAuthMethod method, CancellationToken cancellation, Func<bool> live)
        {
            var plan = EngineSignIn.PlanTerminal(launch, method);
            if (!plan.Allowed)
            {
                ShowCliResult(plan.Reason, "Danger");
                return;
            }

            var question = Loc.F("{0} needs a console window to sign in. This is what will run:\n\n{1}", launch.DisplayName, plan.CommandLine);
            if (!string.IsNullOrWhiteSpace(plan.Note))
                question += "\n\n" + Loc.T(plan.Note);
            if (plan.SkippedEnvironment.Length > 0)
                question += "\n\n" + Loc.F("Ignored for safety: {0}", string.Join(", ", plan.SkippedEnvironment));
            question += "\n\n" + Loc.T("Continue?");
            if (!ConfirmDialog.Ask(this, Title, question, Loc.T("Sign in")))
            {
                ShowCliResult(Loc.T("The sign-in was cancelled."), "Muted");
                return;
            }

            ShowCliResult(Loc.T("Waiting for the console window to close…"), "Muted");
            await EngineSignIn.RunTerminalAsync(plan, launch.WorkingDirectory, SignInTerminalTimeout, cancellation);
            ShowCliResult(Loc.T("Checking the sign-in…"), "Muted");
            var after = await Task.Run(() => EngineProbe.RunAsync(launch, launch.WorkingDirectory, EngineProbe.DefaultTimeout, cancellation, EngineProbe.DefaultTestMessage));
            if (live())
                ShowProbe(after);
        }

        // ---- engines.json ----

        private void OpenEnginesFile()
        {
            try
            {
                var file = CliCatalog.EnsureUserFile(_host.Paths);
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "/select,\"" + file + "\"", UseShellExecute = false });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
            {
                ConfirmDialog.Notify(this, Title, Loc.F("Could not open the folder {0}: {1}", _host.Paths.Root, ex.Message));
            }
        }

        private void BrowseForExecutable()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Engine program"), Filter = Loc.T("Programs (*.exe;*.cmd)|*.exe;*.cmd|All files|*.*"), CheckFileExists = true };
            if (dialog.ShowDialog(this) == true)
                _path.Text = dialog.FileName;
        }
    }
}
