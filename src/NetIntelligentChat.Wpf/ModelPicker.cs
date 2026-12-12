using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Выбор провайдера и модели одним окном, как в OpenCode: кнопка под полем ввода открывает список с поиском.
    /// В списке модели всех провайдеров, активный провайдер первым. Введённое имя, которого в списке нет, можно использовать как свою модель.
    /// </summary>
    internal sealed class ModelPicker
    {
        private readonly Func<ChatSettings> _settings;
        private readonly Action<string, string> _pick;
        private readonly Action _refresh;
        private readonly Action _openSettings;
        private readonly Popup _popup;
        private readonly Border _panel;
        private readonly TextBox _search;
        private readonly TextBlock _placeholder;
        private readonly StackPanel _list = new StackPanel();
        private readonly Button _refreshButton;
        private readonly TextBlock _chipModel = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _chipProvider = new TextBlock { FontSize = Ui.Small, Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120, VerticalAlignment = VerticalAlignment.Center };
        private bool _compact;

        public ModelPicker(Func<ChatSettings> settings, Action<string, string> pick, Action refresh, Action openSettings)
        {
            _settings = settings;
            _pick = pick;
            _refresh = refresh;
            _openSettings = openSettings;

            // ---- кнопка под полем ввода ----
            // Перед названием модели значка нет: блестящая «звёздочка ИИ» ничего не говорит, а название и провайдер говорят всё.
            Chip = new Button { Padding = new Thickness(9, 5, 8, 5), Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            _chipModel.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            _chipProvider.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            var chevron = Icons.Create("chevronDown", 12, "Faint");
            chevron.VerticalAlignment = VerticalAlignment.Center;
            chevron.Margin = new Thickness(7, 1, 0, 0);
            row.Children.Add(_chipModel);
            row.Children.Add(_chipProvider);
            row.Children.Add(chevron);
            Chip.Content = row;
            AutomationProperties.SetAutomationId(Chip, UiIds.Model);
            Chip.Click += (s, e) => Toggle();

            // ---- окно выбора ----
            _search = new TextBox { FontSize = Ui.Body, VerticalAlignment = VerticalAlignment.Center }.Styled("BareTextBox");
            AutomationProperties.SetAutomationId(_search, UiIds.ModelSearch);
            AutomationProperties.SetName(_search, Loc.T("Поиск модели"));
            _placeholder = new TextBlock { Text = Loc.T("Найти модель или ввести имя своей"), FontSize = Ui.Body, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            var searchIcon = Icons.Create("search", 15, "Faint");
            searchIcon.Margin = new Thickness(0, 0, 9, 0);
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            var searchHost = new Grid();
            searchHost.Children.Add(_search);
            searchHost.Children.Add(_placeholder);
            var searchRow = new DockPanel { Margin = new Thickness(12, 9, 12, 9) };
            DockPanel.SetDock(searchIcon, Dock.Left);
            searchRow.Children.Add(searchIcon);
            searchRow.Children.Add(searchHost);
            _search.TextChanged += (s, e) =>
            {
                _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Rebuild();
            };
            _search.PreviewKeyDown += OnSearchKey;

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 370, Content = _list, Margin = new Thickness(0, 0, 0, 2) };
            var divider1 = new Border { Height = 1 }.Themed(Border.BackgroundProperty, "Border");
            var divider2 = new Border { Height = 1, Margin = new Thickness(0, 2, 0, 2) }.Themed(Border.BackgroundProperty, "Border");

            _refreshButton = FooterButton("refresh", Loc.T("Обновить список моделей у провайдера"), () => { Close(); _refresh(); });
            AutomationProperties.SetAutomationId(_refreshButton, UiIds.RefreshModels);
            var settingsButton = FooterButton("sliders", Loc.T("Провайдеры, адреса и ключи…"), () => { Close(); _openSettings(); });

            var stack = new StackPanel();
            stack.Children.Add(searchRow);
            stack.Children.Add(divider1);
            stack.Children.Add(scroll);
            stack.Children.Add(divider2);
            var footer = new StackPanel { Margin = new Thickness(4, 0, 4, 4) };
            footer.Children.Add(_refreshButton);
            footer.Children.Add(settingsButton);
            stack.Children.Add(footer);

            _panel = new Border
            {
                Width = 400,
                CornerRadius = new CornerRadius(Ui.RadiusComposer),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(14, 14, 14, 10), // поля нужны для тени: окно списка прозрачное и без полей её обрежет
                Child = stack,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.3, Color = Colors.Black },
            }.Themed(Border.BackgroundProperty, "Raised").Themed(Border.BorderBrushProperty, "BorderStrong");
            TextElement.SetFontFamily(_panel, UiKit.Font);
            TextElement.SetFontSize(_panel, 13);
            _panel.SetResourceReference(TextElement.ForegroundProperty, "Text");
            ChatTheme.Attach(_panel);

            _popup = new Popup
            {
                PlacementTarget = Chip,
                Placement = PlacementMode.Top,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                VerticalOffset = 6,
                Child = _panel,
            };
            _popup.Opened += (s, e) =>
            {
                _search.Text = "";
                Rebuild();
                _search.Focus();
            };
            Refresh();
        }

        /// <summary>Кнопка в панели под полем ввода.</summary>
        public Button Chip { get; }

        /// <summary>Окно списка. Его нужно положить в то же дерево, что и кнопка, чтобы оно получило оформление.</summary>
        public Popup Popup => _popup;

        public bool IsOpen => _popup.IsOpen;

        /// <summary>Подпись на кнопке по текущим настройкам.</summary>
        public void Refresh()
        {
            var settings = _settings();
            var model = (settings.ModelId ?? "").Trim();
            var provider = settings.BuiltIn.Name;
            if (model.Length == 0)
            {
                _chipModel.Text = Loc.T("Выбрать модель");
                _chipModel.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
                _chipProvider.Text = "";
            }
            else
            {
                _chipModel.Text = model;
                _chipModel.SetResourceReference(TextBlock.ForegroundProperty, "Text");
                _chipProvider.Text = settings.Providers.Count > 1 ? provider : "";
            }
            _chipProvider.Visibility = _compact || _chipProvider.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(Chip, Loc.F("Модель: {0}", (model.Length == 0 ? Loc.T("не выбрана") : model) + (settings.Providers.Count > 1 ? " (" + provider + ")" : "")));
            Chip.ToolTip = UiKit.Tip(model.Length == 0
                ? Loc.T("Модель не выбрана. Откройте список и выберите модель или введите её имя.")
                : Loc.F("Модель «{0}», провайдер «{1}». Нажмите, чтобы выбрать другую.", model, provider));
        }

        /// <summary>Содержимое окна выбора для снимков интерфейса: окно списка без вложенного дерева не рисуется.</summary>
        public FrameworkElement TakePanelForPreview()
        {
            _popup.Child = null;
            Rebuild();
            return _panel;
        }

        /// <summary>Узкое окно: название провайдера на кнопке прячется, остаётся модель.</summary>
        public void Compact(bool compact)
        {
            _compact = compact;
            Refresh();
        }

        public void Toggle()
        {
            _popup.IsOpen = !_popup.IsOpen;
        }

        public void Close() => _popup.IsOpen = false;

        private Button FooterButton(string icon, string text, Action action)
        {
            var button = new Button { Content = UiKit.IconWithText(icon, text, 14, Ui.Body), Padding = new Thickness(10, 8, 10, 8), HorizontalContentAlignment = HorizontalAlignment.Left }
                .Styled("RowButton");
            button.Click += (s, e) => action();
            return button;
        }

        private void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                Chip.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var catalog = ModelCatalog.Build(_settings(), _search.Text);
                var typed = _search.Text.Trim();
                if (ModelCatalog.IsCustomModel(catalog, typed))
                    Pick(_settings().BuiltIn.Id, typed);
                else
                {
                    var first = catalog.SelectMany(p => p.Models).FirstOrDefault();
                    if (first != null)
                        Pick(first.ProviderId, first.Model);
                }
            }
        }

        private void Pick(string providerId, string model)
        {
            Close();
            Chip.Focus(); // фокус был в закрывшемся окне: возвращаем на кнопку, иначе Tab продолжится «в никуда»
            _pick(providerId, model);
        }

        private void Rebuild()
        {
            _list.Children.Clear();
            var settings = _settings();
            var typed = (_search?.Text ?? "").Trim();
            var catalog = ModelCatalog.Build(settings, typed);

            if (typed.Length > 0 && ModelCatalog.IsCustomModel(catalog, typed))
            {
                var custom = new Button { Content = UiKit.IconWithText("plus", Loc.F("Использовать «{0}»", typed), 14, Ui.Body, "Accent"), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(4, 4, 4, 0) }.Styled("RowButton");
                AutomationProperties.SetName(custom, Loc.F("Использовать «{0}»", typed));
                custom.Click += (s, e) => Pick(settings.BuiltIn.Id, typed);
                _list.Children.Add(custom);
            }

            foreach (var provider in catalog)
            {
                var header = new DockPanel { Margin = new Thickness(14, 12, 14, 4) };
                var name = new TextBlock { Text = provider.ProviderName, FontSize = Ui.Caption, FontWeight = FontWeights.SemiBold }.Themed(TextBlock.ForegroundProperty, "Muted");
                header.Children.Add(name);
                if (provider.ActiveProvider && catalog.Count > 1)
                {
                    var tag = new TextBlock { Text = Loc.T("текущий"), FontSize = Ui.Caption, Margin = new Thickness(8, 0, 0, 0) }.Themed(TextBlock.ForegroundProperty, "Faint");
                    header.Children.Add(tag);
                }
                _list.Children.Add(header);

                if (provider.NoModels)
                {
                    _list.Children.Add(new TextBlock
                    {
                        Text = Loc.T("Список моделей не загружен. Нажмите «Обновить список» ниже или введите имя модели в поиске."),
                        FontSize = Ui.Small,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(14, 2, 14, 8),
                    }.Themed(TextBlock.ForegroundProperty, "Faint"));
                    continue;
                }

                foreach (var model in provider.Models)
                    _list.Children.Add(ModelRow(model, catalog.Count > 1));
            }

            if (catalog.Count == 0 && typed.Length > 0 && !ModelCatalog.IsCustomModel(catalog, typed))
                _list.Children.Add(new TextBlock { Text = Loc.T("Ничего не найдено."), FontSize = Ui.Small, Margin = new Thickness(14, 12, 14, 12) }.Themed(TextBlock.ForegroundProperty, "Faint"));
            else if (catalog.Count == 0 && typed.Length == 0)
                _list.Children.Add(new TextBlock { Text = Loc.T("Провайдеров пока нет. Добавьте их в настройках."), FontSize = Ui.Small, Margin = new Thickness(14, 12, 14, 12) }.Themed(TextBlock.ForegroundProperty, "Faint"));
        }

        private UIElement ModelRow(ModelChoice model, bool showProvider)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (model.Active)
            {
                var check = Icons.Create("check", 14, "Accent", 1.9);
                check.HorizontalAlignment = HorizontalAlignment.Left;
                grid.Children.Add(check);
            }
            var text = new TextBlock { Text = model.Model, FontSize = Ui.Body, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
                .Themed(TextBlock.ForegroundProperty, model.Active ? "Accent" : "Text");
            if (model.Active)
                text.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var button = new Button { Content = grid, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(4, 0, 4, 0) }.Styled("RowButton");
            AutomationProperties.SetAutomationId(button, UiIds.ModelItem);
            AutomationProperties.SetName(button, (showProvider ? model.ProviderName + " · " : "") + model.Model);
            button.Click += (s, e) => Pick(model.ProviderId, model.Model);
            return button;
        }
    }
}
