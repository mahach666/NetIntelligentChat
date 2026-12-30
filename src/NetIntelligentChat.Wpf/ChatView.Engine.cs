using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Who answers: the window with the models of all providers and agent programs, and the limits of an external engine. What an engine offers is remembered from
    /// its last start; opening the window starts the engine in use, because only a running engine can tell the present state.
    /// </summary>
    public sealed partial class ChatView
    {
        private EngineLimitsMenu _engineLimits;
        private Button _engineUpdate;
        private Button _settingsButton;
        private bool _updateShown;
        private EngineState _engineLast = EngineState.Empty;
        private string _engineLastId;
        private bool _engineAsked;
        private string _engineProblem;
        private readonly Dictionary<string, EngineState> _knownEngines = new Dictionary<string, EngineState>();
        private string _refreshedProvider;
        private string _refreshNote;
        private Task _closing = Task.CompletedTask;

        private bool External => _host.Settings.EngineId != EngineIds.BuiltIn;

        private bool UpdateOffered => _host.Updates?.Current?.InstallAsync != null || _host.EngineUpdates?.Current?.InstallAsync != null;

        private void BuildModelPicker()
        {
            _picker = new ModelPicker(filter => ModelCatalog.Build(_host.Settings, filter, EngineOffers()), ModelsNote, NewChatWarning);
            _picker.Footer.Children.Insert(0, FooterButton(Loc.T("Settings"), "model"));
            _engineUpdate = FooterButton(Loc.T("Check for updates"), "updates");
            _picker.Footer.Children.Add(_engineUpdate);
            _picker.Opened += () =>
            {
                _knownEngines.Clear();
                _refreshNote = null;
                _ = LookForEnginesAsync();
                if (External)
                    AskEngine();
            };
            _picker.ModelPicked += choice =>
            {
                RunGuarded(() => OnModelPicked(choice));
                _input.Focus(); // the next thing to do is to write
            };
            _picker.EffortPicked += effort => RunGuarded(() => OnEffortPicked(effort));
            _picker.RefreshAsked += providerId => _ = RefreshModelsAsync(providerId);
            _engineLimits = new EngineLimitsMenu(AskEngine);
            // A button with nothing behind it goes away only after its list is closed: the list stands at the button and tells the reason.
            _engineLimits.Popup.Closed += (s, e) => UpdateEngineControls();
        }

        private void UpdateSettingsButton()
        {
            var offered = UpdateOffered;
            if (_settingsButton == null || offered == _updateShown)
                return;
            _updateShown = offered;
            _settingsButton.Content = UiKit.IconWithText("sliders", offered ? Loc.T("Update available") : Loc.T("Settings"), 15, Ui.Body, "Text");
        }

        private Button FooterButton(string text, string tab)
        {
            var button = new Button { Content = text, FontSize = Ui.Small, Padding = new Thickness(8, 5, 8, 5) }.Styled("GhostButton");
            button.Click += (s, e) =>
            {
                _picker.Close();
                RunGuarded(() => OpenSettings(tab, UpdateEngineControls));
            };
            return button;
        }

        /// <summary>The live state of the engine, else the last known one. The limits belong to the account, so they stay when a new conversation starts.</summary>
        private EngineState EngineStateNow()
        {
            var id = _host.Settings.EngineId;
            var live = _sessionEngine == id ? (_connection as IEngineControls)?.State : null;
            if (live == null)
            {
                if (_engineLastId != id || _engineLast.Models.Count == 0)
                    _engineLast = _host.KnownEngine(id);
            }
            else if (live.Limits == null && live.HasLimits && _engineLastId == id && _engineLast.Limits != null)
            {
                var limits = _engineLast;
                _engineLast = live.Copy();
                _engineLast.Limits = limits.Limits;
                _engineLast.LimitsAt = limits.LimitsAt;
            }
            else
            {
                _engineLast = live;
            }
            _engineLastId = id;
            return _engineLast;
        }

        private void UpdateEngineControls()
        {
            UpdateSettingsButton();
            UpdateModelPicker();
            if (!External)
            {
                _engineLimits.Close();
                _engineLimits.Chip.Visibility = Visibility.Collapsed;
                return;
            }

            var state = EngineStateNow();
            var limited = state.HasLimits && (state.Limits == null || state.Limits.Count > 0);
            _engineLimits.Chip.Visibility = limited || _engineLimits.Popup.IsOpen ? Visibility.Visible : Visibility.Collapsed;
            _engineLimits.Show(state, EngineNote(), DateTime.UtcNow);
        }

        private string EngineNote() => _engineAsked ? Loc.F("Asking {0}…", EngineIds.DisplayName(_host.Settings.EngineId)) : _engineProblem ?? "";

        // ---- the model window ----

        /// <summary>The programs found on this computer, the engines the user has set up and the one in use.</summary>
        private IEnumerable<EngineOffer> EngineOffers()
        {
            var settings = _host.Settings;
            var ids = _installedEngines.Select(e => e.Key);
            if (_host.HasModule(ModuleIds.ExternalEngines) && settings.EngineSettings != null)
                ids = ids.Concat(settings.EngineSettings.Where(e => !string.IsNullOrWhiteSpace(e.Value?.ModelId) || !string.IsNullOrWhiteSpace(e.Value?.ExecutablePath)).Select(e => e.Key));
            if (External)
                ids = ids.Concat(new[] { settings.EngineId });
            return ids.Distinct().Select(id => new EngineOffer { Id = id, Name = EngineIds.DisplayName(id), State = StateOf(id) }).ToArray();
        }

        private EngineState StateOf(string engineId)
        {
            if (engineId == _host.Settings.EngineId)
                return EngineStateNow();
            if (!_knownEngines.TryGetValue(engineId, out var state))
                _knownEngines[engineId] = state = _host.KnownEngine(engineId); // from a file: not at every typed letter
            return state;
        }

        private string ModelsNote(ProviderChoices provider)
        {
            if (_busy)
                return Loc.T("The agent is answering: another model can be chosen after that.");
            if (provider == null)
                return null;
            if (provider.ProviderId != null)
                return provider.ProviderId == _refreshedProvider ? _refreshNote : null;
            if (!provider.ActiveProvider)
                return null;
            var note = EngineNote();
            return note.Length == 0 && EngineStateNow().Models.Count == 0 && _connection?.IsStarted == true ? Loc.T("This engine offers no models to choose from.") : note;
        }

        /// <summary>Another engine cannot go on with the conversation: every engine keeps its own.</summary>
        private string NewChatWarning(ProviderChoices provider)
        {
            if (provider.EngineId == _host.Settings.EngineId || _welcome != null)
                return null;
            var name = provider.EngineId == EngineIds.BuiltIn ? provider.ProviderName : EngineIds.DisplayName(provider.EngineId);
            return _host.Settings.SaveHistory
                ? Loc.F("{0} answers in a new chat. This conversation stays in the chat list.", name)
                : Loc.F("{0} answers in a new chat. This conversation is not saved and will be lost.", name);
        }

        /// <summary>
        /// The button and the window by the present settings. The built-in agent has the effort row only where choosing makes sense: the model looks like a reasoning
        /// one, a choice was already made or the user turned the row on for all models. External engines tell their efforts themselves.
        /// </summary>
        private void UpdateModelPicker()
        {
            var settings = _host.Settings;
            var current = ModelCatalog.Build(settings, null, External ? new[] { new EngineOffer { Id = settings.EngineId, Name = EngineIds.DisplayName(settings.EngineId), State = EngineStateNow() } } : null)
                .SelectMany(p => p.Models).FirstOrDefault(m => m.Active);
            var title = current?.Title ?? "";
            var efforts = new List<ChoiceOption>();
            string chosen, provider, tooltip, hint;
            if (External)
            {
                var state = EngineStateNow();
                // While the engine decides itself, its present model says more than the word "default".
                if (current.Model.Length == 0 && state.DefaultModelId == null)
                    title = state.FindModel(state.ModelId)?.Name ?? title;
                provider = current.ProviderName;
                tooltip = Loc.F("Engine: {0}", provider) + "\n" + Loc.F("Model: {0}", title) + (string.IsNullOrEmpty(current.Description) ? "" : ". " + current.Description);
                hint = Loc.T("How much the model “thinks” before answering (effort).");
                chosen = (settings.EffortId ?? "").Trim();
                var offered = state.EffortsOf(settings.ModelId);
                if (offered.Count > 0 || chosen.Length > 0)
                {
                    efforts.Add(new ChoiceOption("", "gauge", "Muted", ReasoningEffort.Title(ReasoningEffort.Auto), Loc.T("The engine decides for this model.")));
                    efforts.AddRange(offered.Select(EngineEffortOption));
                    if (efforts.All(o => o.Id != chosen))
                        efforts.Add(EngineEffortOption(new EngineChoice { Id = chosen }));
                }
            }
            else
            {
                provider = settings.Providers.Count > 1 ? settings.BuiltIn.Name : "";
                tooltip = title.Length == 0
                    ? Loc.T("No model chosen. Open the list and pick a model or type its name.")
                    : Loc.F("Model “{0}”, provider “{1}”. Click to choose another.", title, settings.BuiltIn.Name);
                hint = Loc.T("How much the model “thinks” before answering (effort). Not every model or provider honours it: if the provider rejects it, the chat sends the request without it.");
                chosen = settings.GetEffort(settings.BuiltIn.Id, title);
                if (title.Length > 0 && (settings.AlwaysShowEffort || chosen.Length > 0 || ReasoningEffort.Likely(title)))
                    efforts = EffortOptions();
            }

            _picker.SetEfforts(efforts, chosen, hint);
            _picker.Describe(provider, title, chosen.Length == 0 ? "" : efforts.First(o => o.Id == chosen).Title, tooltip);
            _engineUpdate.Visibility = _host.EngineUpdates == null ? Visibility.Collapsed : Visibility.Visible;
            _engineUpdate.Content = _host.EngineUpdates?.Current?.InstallAsync != null ? Loc.T("Update available") : Loc.T("Check for updates");
            _picker.Update();
        }

        private void OnModelPicked(ModelChoice choice)
        {
            if (choice.Active)
                return;
            if (External && choice.EngineId == _host.Settings.EngineId)
            {
                ChooseForEngine(choice.Model, null);
                return;
            }
            var settings = _host.Settings.Clone();
            settings.ChooseModel(choice.EngineId, choice.ProviderId, choice.Model);
            if (choice.EngineId != EngineIds.BuiltIn)
            {
                settings.EffortId = StateOf(choice.EngineId).EffortFor(choice.Model, settings.EffortId);
                settings.RememberEngine();
            }
            _host.ApplySettings(settings);
        }

        private async Task RefreshModelsAsync(string providerId)
        {
            void Tell(string note)
            {
                _refreshedProvider = providerId;
                _refreshNote = note;
                UpdateModelPicker();
            }
            Tell(Loc.T("Requesting the model list…"));
            try
            {
                var models = await Task.Run(() => _host.RefreshModelsAsync(providerId, CancellationToken.None));
                Tell(models.Count == 0 ? Loc.T("The provider returned an empty list: type the model name by hand.") : null);
            }
            catch (Exception ex) when (ex is AgentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Tell(ex.Message);
            }
        }

        private static ChoiceOption EngineEffortOption(EngineChoice effort)
        {
            switch (effort.Id)
            {
                case ReasoningEffort.Low:
                    return new ChoiceOption(effort.Id, "gauge", "Muted", ReasoningEffort.Title(effort.Id), Loc.T("Faster and cheaper: the model reasons briefly."));
                case ReasoningEffort.Medium:
                    return new ChoiceOption(effort.Id, "gauge", "Muted", ReasoningEffort.Title(effort.Id), Loc.T("A balance of speed and quality."));
                case ReasoningEffort.High:
                    return new ChoiceOption(effort.Id, "gauge", "Accent", ReasoningEffort.Title(effort.Id), Loc.T("Slower and costlier: for hard questions and data analysis."));
                case "xhigh":
                    return new ChoiceOption(effort.Id, "gauge", "Accent", Loc.T("Extra high"), Loc.T("Longer than High: for long and complicated work."));
                case "max":
                    return new ChoiceOption(effort.Id, "gauge", "Accent", Loc.T("Maximum"), Loc.T("The longest reasoning. It uses up the limits fastest."));
                default:
                    return new ChoiceOption(effort.Id, "gauge", "Muted", string.IsNullOrWhiteSpace(effort.Name) ? effort.Id : effort.Name, effort.Description ?? "");
            }
        }

        // ---- asking the engine ----

        /// <summary>Starts the engine if it does not run yet: only then it tells its models and limits. A failure is shown in the list, not in the conversation.</summary>
        private void AskEngine()
        {
            if (_engineAsked || _busy)
                return;
            _engineProblem = null;
            if (_connection?.IsStarted == true)
            {
                if (_connection is IEngineControls controls)
                    _ = Task.Run(() => controls.RefreshLimitsAsync(CancellationToken.None));
                UpdateEngineControls(); // the time left until a renewal
                return;
            }
            _engineAsked = true;
            UpdateEngineControls();
            var generation = _generation;
            if (_session != null || !_host.HasToolSources)
                PrepareEngine(generation);
            else // the application's modules are foreign code and may take seconds, see WithSession
                _host.PrepareConversationAsync().ContinueWith(_ => Post(() => PrepareEngine(generation)), TaskScheduler.Default);
        }

        private void PrepareEngine(int generation)
        {
            var current = generation == _generation;
            if (current)
            {
                try
                {
                    _engineProblem = OpenSession();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) // the list was opened by an event of the host's window
                {
                    _host.Log.Write("engine-prepare-failed", new { type = ex.GetType().Name, ex.Message });
                    _engineProblem = ex.Message;
                }
            }
            if (!current || _engineProblem != null)
            {
                _engineAsked = false;
                UpdateEngineControls();
                return;
            }
            var session = _session;
            _ = Task.Run(async () =>
            {
                string problem;
                try
                {
                    problem = await session.PrepareAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    _host.Log.Write("engine-prepare-failed", new { type = ex.GetType().Name, ex.Message });
                    problem = ex.Message;
                }
                Post(() =>
                {
                    _engineAsked = false;
                    if (generation == _generation)
                        _engineProblem = problem;
                    UpdateEngineControls();
                });
            });
        }

        private void WatchEngine(IAgentConnection connection, int generation)
        {
            if (connection is IEngineControls controls)
            {
                controls.StateChanged += () => Post(() =>
                {
                    if (generation == _generation)
                        UpdateEngineControls();
                });
            }
        }

        // ---- the choice ----

        /// <param name="model">null: the same model.</param>
        /// <param name="effort">null: the same effort if the model has it.</param>
        private void ChooseForEngine(string model, string effort)
        {
            var settings = _host.Settings;
            var engine = settings.EngineId;
            var before = new { Model = settings.ModelId, Effort = settings.EffortId };
            var state = EngineStateNow();
            var newModel = model ?? before.Model ?? "";
            var newEffort = effort ?? state.EffortFor(newModel, before.Effort);
            if (newModel == (before.Model ?? "") && newEffort == (before.Effort ?? ""))
                return;

            _host.SetEngineChoice(engine, newModel, newEffort);
            UpdateHeader();
            SetStatus(Loc.T("The choice applies to the next answer."));
            if (_session == null)
                return;
            _record.Model = newModel;
            var session = _session;
            var generation = _generation;
            _ = Task.Run(async () =>
            {
                try
                {
                    var live = await session.ChooseEngineModelAsync(newModel, newEffort).ConfigureAwait(false);
                    Post(() =>
                    {
                        if (!live && generation == _generation)
                            RestartEngine();
                    });
                }
                catch (AgentException ex)
                {
                    Post(() =>
                    {
                        if (generation != _generation)
                            return;
                        // The buttons have to show what is in force. The engine may have taken the model and refused only the effort.
                        var state = (_connection as IEngineControls)?.State;
                        var kept = state == null ? before.Model : state.ChosenModelId;
                        _host.SetEngineChoice(engine, kept, state == null ? before.Effort : state.EffortId ?? "");
                        _record.Model = kept;
                        UpdateHeader();
                        SetStatus(IdleHint);
                        Add(MessageFactory.Error(ex.Message));
                    });
                }
            });
        }

        /// <summary>The engine takes the choice only at its start. It keeps the conversation itself, so the user has to know that it only gets the text again.</summary>
        private void RestartEngine()
        {
            var talked = _connection?.IsStarted == true && _welcome == null;
            KeepHistoryAndReset();
            UpdateEngineControls();
            if (talked)
                Add(MessageFactory.Notice(Loc.T("The engine will be started anew with the next message. It gets the text of this chat again, but not the earlier results of its tools.")));
        }

        /// <summary>The program of the engine is about to be replaced: a running one is locked by Windows.</summary>
        private void OnEngineReleasing(ICollection<Task> closing) => RunGuarded(() =>
        {
            if (External && _session != null)
            {
                var interrupted = _busy;
                RestartEngine();
                if (interrupted)
                    Add(MessageFactory.Notice(Loc.T("The answer was interrupted because the engine is being updated.")));
            }
            closing.Add(_closing);
        });

        /// <summary>The limits of the external engine for a snapshot.</summary>
        internal FrameworkElement PreviewEngineLimits() => _engineLimits.TakePanelForPreview();

        internal void PreviewChooseForEngine(string model, string effort) => ChooseForEngine(model, effort);

        internal void PreviewAskEngine() => AskEngine();

        internal void PreviewPickModel(ModelChoice choice) => OnModelPicked(choice);

        internal void PreviewInstalledEngines(params string[] ids) => _installedEngines = ids.Select(id => new KeyValuePair<string, string>(id, EngineIds.DisplayName(id))).ToArray();

        /// <summary>Shows this state as if the engine had told it.</summary>
        internal void PreviewEngineState(EngineState state)
        {
            _engineLast = state;
            _engineLastId = _host.Settings.EngineId;
            UpdateEngineControls();
        }
    }
}
