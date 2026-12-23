using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Who answers, with one button under the input box and one window: the providers and the agent programs on the left, the models of the one looked at
    /// on the right, the reasoning effort below. Looking through the left column changes nothing, only picking a model does. The search goes over all models;
    /// a typed name that is not in the list can be used as your own model.
    /// </summary>
    internal sealed class ModelPicker
    {
        private readonly Func<string, List<ProviderChoices>> _catalog;
        private readonly Func<ProviderChoices, string> _note;
        private readonly Func<ProviderChoices, string> _warning;
        private readonly Popup _popup;
        private readonly Border _panel;
        private readonly TextBox _search;
        private readonly StackPanel _rail = new StackPanel { Margin = new Thickness(4) };
        private readonly StackPanel _list = new StackPanel { Margin = new Thickness(4) };
        private readonly ScrollViewer _listScroll;
        private readonly Grid _railHost = new Grid { Width = 168 };
        private readonly Border _below = new Border { Padding = new Thickness(16, 8, 12, 8) };
        private readonly Border _belowLine = Line();
        private readonly Button _refreshButton;
        private readonly TextBlock _chipProvider = ChipText("Faint", 120);
        private readonly TextBlock _chipModel = ChipText("Text", 230);
        private readonly TextBlock _chipEffort = ChipText("Muted", 110);
        private readonly TextBlock _dot1 = ChipText("Faint", 20);
        private readonly TextBlock _dot2 = ChipText("Faint", 20);
        private bool _compact;
        private ProviderChoices _browsed;
        private IReadOnlyList<ChoiceOption> _efforts = new ChoiceOption[0];
        private string _effort = "";
        private string _effortHint = "";
        private string _shown;
        private string _shownList;

        /// <param name="catalog">The providers and the programs with the models that match the typed text.</param>
        /// <param name="note">A line above the models: what the list is waiting for or what went wrong.</param>
        /// <param name="warning">What happens to the conversation if a model from there is picked; empty: nothing.</param>
        public ModelPicker(Func<string, List<ProviderChoices>> catalog, Func<ProviderChoices, string> note, Func<ProviderChoices, string> warning)
        {
            _catalog = catalog;
            _note = note;
            _warning = warning;

            // ---- the button under the input box ----
            // There is no icon before the model name: a shiny "AI sparkle" says nothing, while the name and the provider say it all.
            Chip = new Button { Padding = new Thickness(9, 5, 8, 5), Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            _chipModel.FontWeight = FontWeights.SemiBold;
            _dot1.Text = _dot2.Text = "·";
            _dot1.Margin = _dot2.Margin = new Thickness(5, 0, 5, 0);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var chevron = Icons.Create("chevronDown", 12, "Faint");
            chevron.VerticalAlignment = VerticalAlignment.Center;
            chevron.Margin = new Thickness(7, 1, 0, 0);
            foreach (var part in new[] { _chipProvider, _dot1, _chipModel, _dot2, _chipEffort, chevron })
                row.Children.Add(part);
            Chip.Content = row;
            AutomationProperties.SetAutomationId(Chip, UiIds.Model);
            Chip.Click += (s, e) => _popup.IsOpen = !_popup.IsOpen;

            // ---- the window ----
            _search = new TextBox { FontSize = Ui.Body, VerticalAlignment = VerticalAlignment.Center }.Styled("BareTextBox");
            AutomationProperties.SetAutomationId(_search, UiIds.ModelSearch);
            AutomationProperties.SetName(_search, Loc.T("Search models"));
            var placeholder = new TextBlock { Text = Loc.T("Search all models or type a name"), FontSize = Ui.Body, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            var searchIcon = Icons.Create("search", 15, "Faint");
            searchIcon.Margin = new Thickness(0, 0, 9, 0);
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            var searchHost = new Grid();
            searchHost.Children.Add(_search);
            searchHost.Children.Add(placeholder);
            var searchRow = new DockPanel { Margin = new Thickness(14, 10, 12, 10) };
            DockPanel.SetDock(searchIcon, Dock.Left);
            searchRow.Children.Add(searchIcon);
            searchRow.Children.Add(searchHost);
            _search.TextChanged += (s, e) =>
            {
                placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Update();
            };

            _railHost.Children.Add(Scroll(_rail));
            _railHost.Children.Add(new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right }.Themed(Border.BackgroundProperty, "Border"));

            Footer = new WrapPanel { Margin = new Thickness(8, 4, 8, 6) };
            _refreshButton = new Button { Content = Loc.T("Refresh the list"), FontSize = Ui.Small, Padding = new Thickness(8, 5, 8, 5) }.Styled("GhostButton");
            AutomationProperties.SetAutomationId(_refreshButton, UiIds.RefreshModels);
            _refreshButton.Click += (s, e) => RefreshAsked?.Invoke(_browsed.ProviderId);
            Footer.Children.Add(_refreshButton);

            _listScroll = Scroll(_list);
            var lists = new DockPanel();
            DockPanel.SetDock(_railHost, Dock.Left);
            lists.Children.Add(_railHost);
            lists.Children.Add(_listScroll);

            // The height is fixed: nothing the user is about to click may move when another provider is looked at.
            var body = new Grid { Height = 420 };
            foreach (var part in new UIElement[] { searchRow, Line(), lists, _belowLine, _below, Line(), Footer }) // Tab goes in this order
            {
                Grid.SetRow(part, body.RowDefinitions.Count);
                body.RowDefinitions.Add(new RowDefinition { Height = part == lists ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                body.Children.Add(part);
            }

            // Tab passes a list in one step, the arrows walk along it.
            KeyboardNavigation.SetTabNavigation(_rail, KeyboardNavigationMode.Once);
            KeyboardNavigation.SetTabNavigation(_list, KeyboardNavigationMode.Once);
            KeyboardNavigation.SetDirectionalNavigation(_rail, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(_list, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
            _panel = ChoiceMenu.CreatePanel(body, 540);
            _panel.PreviewKeyDown += OnKey;
            _popup = ChoiceMenu.CreatePopup(Chip, _panel);
            _popup.Opened += (s, e) =>
            {
                _browsed = null; // starts from the one in use
                _shown = _shownList = null;
                _search.Text = "";
                Opened?.Invoke();
                Update();
                _search.Focus();
            };
        }

        /// <summary>The window was opened.</summary>
        public event Action Opened;

        public event Action<ModelChoice> ModelPicked;

        public event Action<string> EffortPicked;

        /// <summary>The model list of this provider of the built-in agent has to be asked for anew.</summary>
        public event Action<string> RefreshAsked;

        /// <summary>A button in the panel under the input box.</summary>
        public Button Chip { get; }

        /// <summary>The list window. It has to be put into the same tree as the button so that it gets the styling.</summary>
        public Popup Popup => _popup;

        /// <summary>An answer is being given: another model would cut it off, so only the effort can be chosen.</summary>
        public bool Locked { get; set; }

        /// <summary>The links under the lists.</summary>
        public WrapPanel Footer { get; }

        /// <summary>The caption on the button. An empty model: nothing is chosen yet; an empty provider or effort is not shown.</summary>
        public void Describe(string provider, string model, string effort, string tooltip)
        {
            _chipProvider.Text = provider;
            _chipModel.Text = model.Length == 0 ? Loc.T("Choose a model") : model;
            _chipModel.SetResourceReference(TextBlock.ForegroundProperty, model.Length == 0 ? "Warn" : "Text");
            _chipEffort.Text = effort;
            ShowChip();
            AutomationProperties.SetName(Chip, Loc.F("Model: {0}", (model.Length == 0 ? Loc.T("not chosen") : model) + (provider.Length > 0 ? " (" + provider + ")" : ""))
                + (effort.Length > 0 ? ". " + Loc.T("Effort") + ": " + effort : ""));
            Chip.ToolTip = UiKit.Tip(tooltip);
        }

        /// <summary>The reasoning efforts of the model in use, the first one is "auto"; none: the model has no such choice.</summary>
        public void SetEfforts(IReadOnlyList<ChoiceOption> efforts, string chosen, string hint)
        {
            _efforts = efforts;
            _effort = chosen;
            _effortHint = hint;
        }

        /// <summary>A narrow window: only the model stays on the button.</summary>
        public void Compact(bool compact)
        {
            _compact = compact;
            ShowChip();
        }

        public void Close() => _popup.IsOpen = false;

        /// <summary>The content of the window for interface snapshots: a window without a nested tree is not drawn.</summary>
        public FrameworkElement TakePanelForPreview(string browse = null, string search = "")
        {
            _popup.Child = null;
            _browsed = browse == null ? null : _catalog("").First(p => p.ProviderName == browse);
            _search.Text = search;
            Update();
            return _panel;
        }

        private void ShowChip()
        {
            _chipModel.MaxWidth = _compact ? 130 : 230;
            _chipProvider.Visibility = _dot1.Visibility = !_compact && _chipProvider.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _chipEffort.Visibility = _dot2.Visibility = !_compact && _chipEffort.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                Chip.Focus();
            }
            else if (_search.IsKeyboardFocusWithin && e.Key == Key.Down)
                FocusRow(_list, null);
            else if (_search.IsKeyboardFocusWithin && e.Key == Key.Enter)
                PickTyped();
            else if (_list.IsKeyboardFocusWithin && e.Key == Key.Left && _railHost.IsVisible)
                FocusRow(_rail, KeyOf(_browsed));
            else if (_rail.IsKeyboardFocusWithin && e.Key == Key.Right)
                FocusRow(_list, null);
            else
                return;
            e.Handled = true;
        }

        /// <summary>Enter in the search: the model with this very name, else the first one found, and if nothing is found, the typed name itself.</summary>
        private void PickTyped()
        {
            var typed = _search.Text.Trim();
            if (typed.Length == 0 || Locked)
                return;
            var catalog = _catalog(typed);
            var found = catalog.SelectMany(p => p.Models).ToList();
            var choice = found.FirstOrDefault(m => m.Model == typed) ?? found.FirstOrDefault() ?? Custom(catalog, typed);
            if (choice != null)
                Pick(choice);
        }

        /// <summary>The typed name as a model of the provider looked at. Not for a program: it tells its models itself, and its settings take any name.</summary>
        private ModelChoice Custom(List<ProviderChoices> catalog, string typed) =>
            _browsed?.ProviderId != null && ModelCatalog.IsCustomModel(catalog, typed, _browsed.ProviderId)
                ? new ModelChoice { ProviderId = _browsed.ProviderId, ProviderName = _browsed.ProviderName, Model = typed, Title = typed }
                : null;

        private void Pick(ModelChoice choice)
        {
            Close();
            Chip.Focus(); // the focus was in the window that closed: return it to the button, otherwise Tab would continue "nowhere"
            ModelPicked?.Invoke(choice);
        }

        // ---- drawing ----

        /// <summary>Shows the present state in the open window. Rows that say the same stay: new ones would lose a click that has just begun.</summary>
        public void Update()
        {
            if (!_popup.IsOpen && _popup.Child != null)
                return;
            var typed = _search.Text.Trim();
            var catalog = _catalog(typed);
            if (typed.Length == 0)
                _browsed = catalog.FirstOrDefault(p => KeyOf(p) == KeyOf(_browsed)) ?? catalog.FirstOrDefault(p => p.ActiveProvider) ?? catalog.FirstOrDefault();
            else if (_browsed == null)
                _browsed = _catalog("").FirstOrDefault(p => p.ActiveProvider);
            var browsing = typed.Length == 0 && _browsed != null;
            var note = browsing || Locked ? _note(_browsed) ?? "" : "";
            var warning = browsing && !Locked ? _warning(_browsed) ?? "" : "";
            var efforts = browsing && _browsed.ActiveProvider ? _efforts : new ChoiceOption[0];

            var shown = string.Join("\n", new[] { typed, KeyOf(_browsed), note, warning, _effort, Locked.ToString() }
                .Concat(efforts.Select(o => o.Id + "\t" + o.Title))
                .Concat(catalog.SelectMany(p => new[] { KeyOf(p) + "\t" + p.ProviderName + "\t" + p.ActiveProvider + "\t" + _warning(p) }
                    .Concat(p.Models.Select(m => m.Model + "\t" + m.Title + "\t" + m.Description + "\t" + m.Active)))));
            if (shown == _shown)
                return;
            _shown = shown;

            var focus = (Keyboard.FocusedElement as Button)?.Tag;
            var place = new[] { _rail, _list, _below.Child as Panel }.FirstOrDefault(p => p?.IsKeyboardFocusWithin == true);

            _railHost.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
            _refreshButton.Visibility = browsing && !Locked && _browsed.ProviderId != null ? Visibility.Visible : Visibility.Collapsed;
            DrawRail(catalog);
            _list.Children.Clear();
            if (note.Length > 0)
                _list.Children.Add(Hint(note));
            if (browsing)
                DrawModels(_browsed);
            else
                DrawFound(catalog, typed);
            var below = warning.Length > 0 ? WarningRow(warning) : efforts.Count > 0 ? EffortRow(efforts) : null;
            _below.Child = below;
            _below.Visibility = _belowLine.Visibility = below == null ? Visibility.Collapsed : Visibility.Visible;

            var list = typed + "\n" + KeyOf(_browsed);
            if (list != _shownList) // another list starts from its beginning, or from the selected model
            {
                _shownList = list;
                _listScroll.ScrollToTop();
                if (browsing)
                    RowOf(_list, null)?.BringIntoView();
            }

            if (place != null)
                FocusRow(place == _rail || place == _list ? place : below ?? _list, focus);
        }

        private void DrawRail(List<ProviderChoices> catalog)
        {
            _rail.Children.Clear();
            for (var i = 0; i < catalog.Count; i++)
            {
                var provider = catalog[i];
                if (i > 0 && provider.ProviderId == null && catalog[i - 1].ProviderId != null)
                    _rail.Children.Add(new Border { Height = 1, Margin = new Thickness(10, 4, 10, 4) }.Themed(Border.BackgroundProperty, "Border"));
                var button = Row(provider.ProviderName, null, provider.ActiveProvider, checkAtEnd: true);
                if (KeyOf(provider) == KeyOf(_browsed))
                    button.SetResourceReference(Control.BackgroundProperty, "Hover");
                button.Tag = KeyOf(provider);
                AutomationProperties.SetAutomationId(button, UiIds.Provider);
                AutomationProperties.SetName(button, provider.ProviderName + (provider.ActiveProvider ? " (" + Loc.T("current") + ")" : ""));
                button.Click += (s, e) =>
                {
                    _browsed = provider;
                    Update();
                };
                _rail.Children.Add(button);
            }
        }

        private void DrawModels(ProviderChoices provider)
        {
            if (provider.NoModels)
                _list.Children.Add(Hint(Loc.T("The model list is not loaded. Click “Refresh the list” below or type a model name in the search.")));
            foreach (var model in provider.Models)
                _list.Children.Add(ModelRow(model));
        }

        private void DrawFound(List<ProviderChoices> catalog, string typed)
        {
            var before = _list.Children.Count; // the note
            foreach (var provider in catalog.Where(p => p.Models.Count > 0))
            {
                var header = new DockPanel { Margin = new Thickness(10, 8, 10, 4) };
                header.Children.Add(new TextBlock { Text = provider.ProviderName, FontSize = Ui.Caption, FontWeight = FontWeights.SemiBold }.Themed(TextBlock.ForegroundProperty, "Muted"));
                var restarts = !string.IsNullOrEmpty(_warning(provider));
                if (restarts || provider.ActiveProvider)
                    header.Children.Add(new TextBlock { Text = restarts ? Loc.T("New chat") : Loc.T("current"), FontSize = Ui.Caption, Margin = new Thickness(8, 0, 0, 0) }
                        .Themed(TextBlock.ForegroundProperty, restarts ? "Warn" : "Faint"));
                _list.Children.Add(header);
                DrawModels(provider);
            }

            var custom = typed.Length == 0 ? null : Custom(catalog, typed);
            if (custom != null)
            {
                var name = Loc.F("Use “{0}”", typed);
                var button = new Button { Content = UiKit.IconWithText("plus", name + " · " + custom.ProviderName, 14, Ui.Body, "Accent"), Padding = new Thickness(10, 8, 10, 8), Tag = "custom", IsEnabled = !Locked }.Styled("RowButton");
                AutomationProperties.SetName(button, name + " (" + custom.ProviderName + ")");
                button.Click += (s, e) => Pick(custom);
                _list.Children.Add(button);
            }
            else if (_list.Children.Count == before)
                _list.Children.Add(Hint(typed.Length > 0 ? Loc.T("Nothing found.") : Loc.T("There are no providers yet. Add them in Settings.")));
        }

        private Button ModelRow(ModelChoice model)
        {
            var button = Row(model.Title, model.Description, model.Active, checkAtEnd: false);
            button.Tag = KeyOf(model);
            button.IsEnabled = !Locked;
            button.Opacity = Locked ? 0.5 : 1;
            AutomationProperties.SetAutomationId(button, UiIds.ModelItem);
            AutomationProperties.SetName(button, model.ProviderName + " · " + model.Title + (model.Active ? " (" + Loc.T("selected") + ")" : ""));
            button.Click += (s, e) => Pick(model);
            return button;
        }

        private static Button Row(string title, string description, bool active, bool checkAtEnd)
        {
            var grid = new Grid();
            var narrow = new ColumnDefinition { Width = new GridLength(22) };
            var wide = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            grid.ColumnDefinitions.Add(checkAtEnd ? wide : narrow);
            grid.ColumnDefinitions.Add(checkAtEnd ? narrow : wide);
            if (active)
            {
                var check = Icons.Create("check", 14, "Accent", 1.9);
                check.HorizontalAlignment = checkAtEnd ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                check.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(check, checkAtEnd ? 1 : 0);
                grid.Children.Add(check);
            }
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            // The pixel below: on a scaled screen the rounded height of the line cuts the tails of “g” and “p” off.
            texts.Children.Add(new TextBlock { Text = title, FontSize = Ui.Body, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(0, 0, 0, 1) }
                .Themed(TextBlock.ForegroundProperty, active ? "Accent" : "Text"));
            if (!string.IsNullOrWhiteSpace(description))
                texts.Children.Add(new TextBlock { Text = description, FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) }.Themed(TextBlock.ForegroundProperty, "Muted"));
            Grid.SetColumn(texts, checkAtEnd ? 0 : 1);
            grid.Children.Add(texts);
            // The rows cut a long text off, the tooltip has all of it.
            var full = title + (string.IsNullOrWhiteSpace(description) ? "" : "\n" + description);
            return new Button { Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 10, 7), ToolTip = UiKit.Tip(full) }.Styled("RowButton");
        }

        private static Panel WarningRow(string text)
        {
            var row = new DockPanel();
            var icon = Icons.Create("warning", 15, "Warn");
            icon.Margin = new Thickness(0, 1, 9, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = text, FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, "Text"));
            return row;
        }

        /// <summary>The name of the level on the left; on the right "auto" and the levels as dots on a line, the ones up to the chosen level filled.</summary>
        private Panel EffortRow(IReadOnlyList<ChoiceOption> efforts)
        {
            var row = new DockPanel();
            KeyboardNavigation.SetDirectionalNavigation(row, KeyboardNavigationMode.Contained);
            var levels = efforts.Skip(1).ToList();
            var chosen = levels.FindIndex(o => o.Id == _effort);

            var scale = new Grid { Width = levels.Count * 30, Margin = new Thickness(6, 0, 0, 0) };
            scale.Children.Add(new Border { Height = 2, Margin = new Thickness(15, 0, 15, 0), VerticalAlignment = VerticalAlignment.Center }.Themed(Border.BackgroundProperty, "BorderStrong"));
            var dots = new UniformGrid { Rows = 1 };
            for (var i = 0; i < levels.Count; i++)
            {
                var size = i == chosen ? 14 : 10;
                var dot = new Ellipse { Width = size, Height = size, StrokeThickness = 1.5 }
                    .Themed(Shape.FillProperty, i <= chosen ? "Accent" : "Raised").Themed(Shape.StrokeProperty, i <= chosen ? "Accent" : "Faint");
                dots.Children.Add(EffortButton(levels[i], dot, 0));
            }
            scale.Children.Add(dots);
            DockPanel.SetDock(scale, Dock.Right);

            var auto = new TextBlock { Text = efforts[0].Title, FontSize = Ui.Small, FontWeight = chosen < 0 ? FontWeights.SemiBold : FontWeights.Normal }
                .Themed(TextBlock.ForegroundProperty, chosen < 0 ? "Accent" : "Muted");
            var autoButton = EffortButton(efforts[0], auto, 8);
            DockPanel.SetDock(autoButton, Dock.Right);

            row.Children.Add(scale);
            row.Children.Add(autoButton);
            row.Children.Add(new TextBlock
            {
                Text = Loc.T("Effort") + ": " + (chosen < 0 ? efforts[0] : levels[chosen]).Title.ToLowerInvariant(),
                FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = UiKit.Tip(_effortHint),
            }.Themed(TextBlock.ForegroundProperty, "Text"));
            return row;
        }

        private Button EffortButton(ChoiceOption effort, UIElement content, double side)
        {
            var button = new Button { Content = content, Height = 28, Padding = new Thickness(side, 0, side, 0), Tag = effort.Id }.Styled("GhostButton");
            button.ToolTip = UiKit.Tip(effort.Title + (string.IsNullOrEmpty(effort.Description) ? "" : ". " + effort.Description));
            AutomationProperties.SetAutomationId(button, UiIds.Effort + effort.Id);
            AutomationProperties.SetName(button, Loc.T("Effort") + ": " + effort.Title + (effort.Id == _effort ? " (" + Loc.T("selected") + ")" : ""));
            button.Click += (s, e) => EffortPicked?.Invoke(effort.Id);
            return button;
        }

        private void FocusRow(Panel panel, object tag) => RowOf(panel, tag)?.Focus();

        /// <summary>The row with this tag; if there is none, the selected model, else the first row.</summary>
        private Button RowOf(Panel panel, object tag)
        {
            var rows = Buttons(panel).ToArray();
            var selected = panel == _list ? _browsed?.Models.FirstOrDefault(m => m.Active) : null;
            return rows.FirstOrDefault(r => tag != null && Equals(r.Tag, tag)) ?? rows.FirstOrDefault(r => selected != null && Equals(r.Tag, KeyOf(selected))) ?? rows.FirstOrDefault();
        }

        private static IEnumerable<Button> Buttons(Panel panel) =>
            panel.Children.OfType<UIElement>().SelectMany(c => c is Button button ? new[] { button } : c is Panel inner ? Buttons(inner) : new Button[0]);

        private static string KeyOf(ProviderChoices provider) => provider == null ? "" : provider.EngineId + "\t" + provider.ProviderId;

        private static string KeyOf(ModelChoice model) => model.EngineId + "\t" + model.ProviderId + "\t" + model.Model;

        private static TextBlock Hint(string text) =>
            new TextBlock { Text = text, FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8, 10, 8) }.Themed(TextBlock.ForegroundProperty, "Muted");

        private static ScrollViewer Scroll(UIElement content) =>
            new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        private static Border Line() => new Border { Height = 1 }.Themed(Border.BackgroundProperty, "Border");

        private static TextBlock ChipText(string brush, double width) =>
            new TextBlock { FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width, VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, brush);
    }
}
