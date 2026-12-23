using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// The model, the reasoning effort and the limits of an external engine under the input box. What the engine offers is remembered from its last start;
    /// opening one of the lists starts it, because only a running engine can tell the present state.
    /// </summary>
    public sealed partial class ChatView
    {
        private ChoiceMenu _engineModels;
        private EngineLimitsMenu _engineLimits;
        private Button _engineUpdate;
        private Button _settingsButton;
        private bool _updateShown;
        private EngineState _engineLast = EngineState.Empty;
        private string _engineLastId;
        private bool _engineAsked;
        private string _engineProblem;
        private Task _closing = Task.CompletedTask;

        private bool External => _host.Settings.EngineId != EngineIds.BuiltIn;

        private bool UpdateOffered => _host.Updates?.Current?.InstallAsync != null || _host.EngineUpdates?.Current?.InstallAsync != null;

        private void BuildEngineControls()
        {
            _engineModels = new ChoiceMenu(Loc.T("Model"), null, null, id => ChooseForEngine(id, null), 400);
            AutomationProperties.SetAutomationId(_engineModels.Chip, UiIds.EngineModel);
            _engineModels.Opened += AskEngine;
            _engineModels.Footer.Children.Add(FooterButton(Loc.T("Settings"), "model"));
            _engineUpdate = FooterButton(Loc.T("Check for updates"), "updates");
            _engineModels.Footer.Children.Add(_engineUpdate);
            _effortMenu.Opened += () =>
            {
                if (External)
                    AskEngine();
            };
            _engineLimits = new EngineLimitsMenu(AskEngine);
            // A button with nothing behind it goes away only after its list is closed: the list stands at the button and tells the reason.
            _effortMenu.Popup.Closed += (s, e) => UpdateEngineControls();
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
                _engineModels.Close();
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
            var external = External;
            _engineModels.Chip.Visibility = external ? Visibility.Visible : Visibility.Collapsed;
            _engineModels.Chip.IsEnabled = !_busy;
            _effortMenu.Chip.IsEnabled = !external || !_busy;
            if (!external)
            {
                _engineModels.Close();
                _engineLimits.Close();
                _engineLimits.Chip.Visibility = Visibility.Collapsed;
                return;
            }

            var settings = _host.Settings;
            var state = EngineStateNow();
            var name = EngineIds.DisplayName(settings.EngineId);
            var note = _engineAsked ? Loc.F("Asking {0}…", name) : _engineProblem ?? "";

            var options = EngineModelOptions(state, settings.ModelId, out var selected);
            _engineModels.SetOptions(options, selected);
            _engineModels.SetNote(note.Length == 0 && state.Models.Count == 0 && _connection?.IsStarted == true ? Loc.T("This engine offers no models to choose from.") : note);
            var current = options.First(o => o.Id == selected);
            // While the engine decides itself, its present model says more than the word "default".
            var label = selected.Length == 0 && state.DefaultModelId == null ? state.FindModel(state.ModelId)?.Name ?? current.Title : current.Title;
            _engineModels.Describe(Loc.F("Model: {0}", label), Loc.F("Model: {0}", label) + (string.IsNullOrEmpty(current.Description) ? "" : ". " + current.Description), label);
            _engineUpdate.Visibility = _host.EngineUpdates == null ? Visibility.Collapsed : Visibility.Visible;
            _engineUpdate.Content = _host.EngineUpdates?.Current?.InstallAsync != null ? Loc.T("Update available") : Loc.T("Check for updates");

            UpdateEngineEffort(state);
            _effortMenu.SetNote(note);

            var limited = state.HasLimits && (state.Limits == null || state.Limits.Count > 0);
            _engineLimits.Chip.Visibility = limited || _engineLimits.Popup.IsOpen ? Visibility.Visible : Visibility.Collapsed;
            _engineLimits.Show(state, note, DateTime.UtcNow);
        }

        private static List<ChoiceOption> EngineModelOptions(EngineState state, string saved, out string selected)
        {
            var options = new List<ChoiceOption>();
            if (state.DefaultModelId == null)
                options.Add(new ChoiceOption("", "spark", "Muted", Loc.T("Default"), Loc.T("The model set in the engine itself.")));
            foreach (var model in state.Models)
                options.Add(new ChoiceOption(model.Id == state.DefaultModelId ? "" : model.Id, "spark", "Muted", string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name, model.Description ?? ""));
            var id = (saved ?? "").Trim();
            if (id == state.DefaultModelId)
                id = "";
            if (options.All(o => o.Id != id))
                options.Add(new ChoiceOption(id, "spark", "Muted", id, "")); // typed in the settings, or the engine does not offer it any more
            selected = id;
            return options;
        }

        private void UpdateEngineEffort(EngineState state)
        {
            var settings = _host.Settings;
            var chosen = (settings.EffortId ?? "").Trim();
            var efforts = state.EffortsOf(settings.ModelId);
            _effortMenu.Chip.Visibility = efforts.Count > 0 || chosen.Length > 0 || _effortMenu.IsOpen ? Visibility.Visible : Visibility.Collapsed;
            var options = new List<ChoiceOption> { new ChoiceOption("", "gauge", "Muted", ReasoningEffort.Title(ReasoningEffort.Auto), Loc.T("The engine decides for this model.")) };
            options.AddRange(efforts.Select(EngineEffortOption));
            if (options.All(o => o.Id != chosen))
                options.Add(EngineEffortOption(new EngineChoice { Id = chosen }));
            _effortMenu.SetOptions(options, chosen);
            var current = options.First(o => o.Id == chosen);
            var label = Loc.T("Effort") + ": " + current.Title.ToLowerInvariant();
            _effortMenu.Describe(label, Loc.T("How much the model “thinks” before answering (effort).") + " " + current.Description, label);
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
            var newEffort = effort ?? before.Effort ?? "";
            if (effort == null && state.FindModel(newModel)?.Efforts?.All(e => e.Id != newEffort) == true)
                newEffort = "";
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

        /// <summary>The engine takes the choice only at its start. It keeps the conversation itself, so the user has to know that it begins anew.</summary>
        private void RestartEngine()
        {
            var talked = _connection?.IsStarted == true && _welcome == null;
            KeepHistoryAndReset();
            UpdateEngineControls();
            if (talked)
                Add(MessageFactory.Notice(Loc.T("The engine will be started anew with the next message: the earlier conversation context is lost.")));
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

        /// <summary>The model list of the external engine for a snapshot.</summary>
        internal FrameworkElement PreviewEngineModels() => _engineModels.TakePanelForPreview();

        /// <summary>The limits of the external engine for a snapshot.</summary>
        internal FrameworkElement PreviewEngineLimits() => _engineLimits.TakePanelForPreview();

        internal void PreviewChooseForEngine(string model, string effort) => ChooseForEngine(model, effort);

        internal void PreviewAskEngine() => AskEngine();

        /// <summary>Shows this state as if the engine had told it.</summary>
        internal void PreviewEngineState(EngineState state)
        {
            _engineLast = state;
            _engineLastId = _host.Settings.EngineId;
            UpdateEngineControls();
        }
    }
}
