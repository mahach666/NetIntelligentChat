using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Вкладка чата: слева список чатов с поиском, справа беседа на центральной колонке, снизу поле ввода одной карточкой
    /// с выбором модели, режимом записи и доступом агента. Оформление (светлая и тёмная тема) задаёт <see cref="ChatTheme"/>.
    /// Разметка собрана в коде (без XAML), чтобы проект собирался и проверялся в любой среде.
    /// События агента приходят из фоновых потоков и переносятся в UI-поток методом Post.
    /// </summary>
    internal sealed class ChatView : Grid, IDisposable
    {
        private const double SidebarWidth = 260;
        // Колонка беседы: при 14 px это около 90 знаков в строке, дальше глаз теряет начало следующей. Шире её не растягиваем.
        private const double ColumnWidth = 760;

        /// <summary>Подсказка под полем ввода, пока чат ничем не занят: полезнее, чем «Готов к работе».</summary>
        private const string IdleHint = "Enter — отправить, Shift+Enter — новая строка";

        private readonly ChatHost _host;
        private readonly Dispatcher _ui;
        private readonly ColumnDefinition _sidebarColumn = new ColumnDefinition { Width = new GridLength(SidebarWidth) };
        private readonly UIElement _sidebar;
        private readonly ListBox _chatList = new ListBox();
        private readonly TextBox _chatSearch = new TextBox { Padding = new Thickness(32, 7, 10, 7), FontSize = 13 };
        private readonly StackPanel _transcript = new StackPanel { Margin = new Thickness(28, 8, 28, 20), MaxWidth = ColumnWidth };
        private readonly ScrollViewer _scroll;
        private readonly TextBox _input;
        private readonly TextBlock _inputHint;
        private readonly Button _send;
        private readonly Button _stop;
        private readonly ToggleButton _modeRead;
        private readonly ToggleButton _modeWrite;
        private readonly Border _modeBox;
        private readonly ModelPicker _picker;
        private readonly Button _engineChip;
        private readonly TextBlock _engineText;
        private readonly Button _accessChip;
        private readonly TextBlock _accessText;
        private readonly TextBlock _title;
        private readonly TextBlock _dbText;
        private readonly Ellipse _dbDot;
        private readonly Button _themeToggle;
        private readonly TextBlock _status;
        private readonly List<DecisionCard> _openCards = new List<DecisionCard>();
        private readonly Dictionary<string, ToolRow> _toolLines = new Dictionary<string, ToolRow>();

        private ChatRecord _record;
        private ChatSession _session;
        private IAgentConnection _connection;
        private ChatRecorder _recorder;
        private JArray _pendingRestore;
        private string _sessionEngine;
        private AssistantMessage _assistant;
        private FrameworkElement _welcome;
        private ThinkingDots _thinking;
        private bool _busy;
        private bool _updatingMode;
        private bool _updatingList;
        private bool _restoring;
        private int _generation;
        private int _disposed;

        public ChatView(ChatHost host)
        {
            _host = host;
            _ui = host.Ui;
            ChatTheme.Apply(host.Settings.Theme);
            ChatTheme.Attach(this);
            TextElement.SetFontFamily(this, UiKit.Font);
            TextElement.SetFontSize(this, 13.5);
            this.Themed(BackgroundProperty, "Bg");
            SetResourceReference(TextElement.ForegroundProperty, "Text");
            AutomationProperties.SetName(this, host.Title);
            // Линии в 1 px остаются чёткими и при масштабе экрана 125% и 150%, а не расплываются на два пикселя.
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            ColumnDefinitions.Add(_sidebarColumn);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _sidebar = BuildSidebar();
            SetColumn(_sidebar, 0);
            Children.Add(_sidebar);

            var main = new Grid();
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SetColumn(main, 1);
            Children.Add(main);

            // ---- верхняя строка: список чатов, название беседы, база и тема ----
            var top = new Grid { Height = 48, Margin = new Thickness(10, 0, 14, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var toggle = new Button { Content = Icons.Create("sidebar", 17, "Muted"), ToolTip = UiKit.Tip("Показать или скрыть список чатов") }.Styled("IconButton");
            AutomationProperties.SetAutomationId(toggle, UiIds.Sidebar);
            AutomationProperties.SetName(toggle, "Список чатов");
            toggle.Click += (s, e) => ToggleSidebar();

            _title = new TextBlock { FontSize = Ui.Message, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 12, 0) }
                .Themed(TextBlock.ForegroundProperty, "Text");
            AutomationProperties.SetAutomationId(_title, UiIds.ChatTitle);
            SetColumn(_title, 1);

            var topRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dbChip = BuildDatabaseChip(out _dbText, out _dbDot);
            _themeToggle = new Button { Content = Icons.Create("theme", 16, "Muted"), Margin = new Thickness(6, 0, 0, 0) }.Styled("IconButton");
            AutomationProperties.SetAutomationId(_themeToggle, UiIds.ThemeToggle);
            AutomationProperties.SetName(_themeToggle, "Тема оформления");
            _themeToggle.Click += (s, e) => RunGuarded(() => _host.SetTheme(ChatTheme.NextMode()));
            _themeToggle.Visibility = host.Profile.ShowThemeToggle ? Visibility.Visible : Visibility.Collapsed;
            topRight.Children.Add(dbChip);
            topRight.Children.Add(_themeToggle);
            SetColumn(topRight, 2);
            top.Children.Add(toggle);
            top.Children.Add(_title);
            top.Children.Add(topRight);
            SetRow(top, 0);
            main.Children.Add(top);

            // ---- беседа ----
            _transcript.HorizontalAlignment = HorizontalAlignment.Stretch;
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _transcript };
            AutomationProperties.SetAutomationId(_transcript, UiIds.Transcript);
            // Колесо над текстом ответа, блоком кода или таблицей: эти элементы листают сами (по горизонтали или никак) и в WPF «съедают» событие,
            // из-за чего беседа не прокручивалась бы над ними. Передаём колесо беседе; Shift+колесо остаётся внутреннему элементу (горизонтальная прокрутка кода).
            _scroll.PreviewMouseWheel += OnTranscriptWheel;
            SetRow(_scroll, 1);
            main.Children.Add(_scroll);

            // ---- поле ввода одной карточкой: текст сверху, ниже модель, режим, доступ и кнопка отправки ----
            _input = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 46,
                MaxHeight = 200,
                FontSize = Ui.Message,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(2, 2, 2, 4),
            }.Styled("BareTextBox");
            AutomationProperties.SetAutomationId(_input, UiIds.Input);
            AutomationProperties.SetName(_input, "Сообщение агенту");
            _input.PreviewKeyDown += OnInputKeyDown;
            _input.TextChanged += (s, e) =>
            {
                _inputHint.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateSendEnabled();
            };
            _inputHint = new TextBlock { Text = host.Profile.Branding.InputPlaceholder, FontSize = Ui.Message, IsHitTestVisible = false, Margin = new Thickness(5, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            var inputHost = new Grid();
            inputHost.Children.Add(_input);
            inputHost.Children.Add(_inputHint);

            _picker = new ModelPicker(() => _host.Settings, OnModelPicked, () => _ = RefreshModelsAsync(), () => RunGuarded(() => OpenSettings("model")));
            _engineText = new TextBlock { FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 }.Themed(TextBlock.ForegroundProperty, "Text");
            _engineChip = new Button { Content = _engineText, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            _engineChip.Click += (s, e) => RunGuarded(() => OpenSettings("model"));
            AutomationProperties.SetAutomationId(_engineChip, UiIds.Provider);

            _modeRead = new ToggleButton { Content = "Чтение", ToolTip = UiKit.Tip("Только чтение: агент не видит инструментов записи.") }.Styled("SegmentToggle");
            _modeWrite = new ToggleButton { Content = "Запись", ToolTip = UiKit.Tip("Запись: агент может предлагать изменения, каждое из них подтверждается карточкой в этом окне.") }.Styled("SegmentToggleWarn");
            AutomationProperties.SetAutomationId(_modeRead, UiIds.ModeRead);
            AutomationProperties.SetName(_modeRead, "Только чтение");
            AutomationProperties.SetAutomationId(_modeWrite, UiIds.ModeWrite);
            AutomationProperties.SetName(_modeWrite, "Запись с подтверждением");
            // Режим меняется по Checked, а не по Click: автоматизация (UI Automation, экранные дикторы) переключает кнопки через паттерн Toggle без Click.
            _modeRead.Checked += (s, e) => OnModeClicked(WriteMode.ReadOnly);
            _modeWrite.Checked += (s, e) => OnModeClicked(WriteMode.ReadWrite);
            // Щелчок по уже выбранному сегменту снимает отметку: возвращаем её, режим не меняется.
            _modeRead.Unchecked += (s, e) => KeepModeButtons();
            _modeWrite.Unchecked += (s, e) => KeepModeButtons();
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
            modeRow.Children.Add(_modeRead);
            modeRow.Children.Add(_modeWrite);
            _modeBox = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(2), Margin = new Thickness(0, 0, 6, 0), Child = modeRow, VerticalAlignment = VerticalAlignment.Center }
                .Themed(Border.BackgroundProperty, "Surface");
            AutomationProperties.SetAutomationId(_modeBox, UiIds.Mode);
            AutomationProperties.SetName(_modeBox, "Режим записи");
            host.Mode.Changed += OnModeChangedElsewhere;
            _modeBox.Visibility = host.Profile.ShowWriteToggle ? Visibility.Visible : Visibility.Collapsed;

            _accessText = new TextBlock { FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Muted");
            var accessRow = new StackPanel { Orientation = Orientation.Horizontal };
            var accessIcon = Icons.Create("plug", 14, "Muted");
            accessIcon.Margin = new Thickness(0, 0, 7, 0);
            accessIcon.VerticalAlignment = VerticalAlignment.Center;
            accessRow.Children.Add(accessIcon);
            accessRow.Children.Add(_accessText);
            _accessChip = new Button { Content = accessRow }.Styled("ChipButton");
            AutomationProperties.SetAutomationId(_accessChip, UiIds.Access);
            _accessChip.Click += (s, e) => RunGuarded(() => OpenSettings("access"));

            _send = new Button { Content = Icons.Create("send", 16, "AccentText", 2), ToolTip = UiKit.Tip("Отправить (Enter)") }.Styled("RoundSendButton");
            AutomationProperties.SetAutomationId(_send, UiIds.Send);
            AutomationProperties.SetName(_send, "Отправить");
            _send.Click += (s, e) => Send();
            _stop = new Button { Content = Icons.Create("stop", 14, "Text"), Visibility = Visibility.Collapsed, ToolTip = UiKit.Tip("Остановить ответ (Esc)") }.Styled("RoundStopButton");
            AutomationProperties.SetAutomationId(_stop, UiIds.Stop);
            AutomationProperties.SetName(_stop, "Стоп");
            _stop.Click += (s, e) => _session?.CancelTurn();

            var toolbar = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            chips.Children.Add(_picker.Chip);
            chips.Children.Add(_engineChip);
            chips.Children.Add(_modeBox);
            chips.Children.Add(_accessChip);
            var actions = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
            actions.Children.Add(_send);
            actions.Children.Add(_stop);
            SetColumn(actions, 1);
            toolbar.Children.Add(chips);
            toolbar.Children.Add(actions);
            toolbar.Children.Add(_picker.Popup);

            var cardContent = new StackPanel();
            cardContent.Children.Add(inputHost);
            cardContent.Children.Add(toolbar);
            var card = new Border
            {
                CornerRadius = new CornerRadius(Ui.RadiusComposer),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 12, 10),
                Child = cardContent,
            }.Themed(Border.BackgroundProperty, "Raised").Themed(Border.BorderBrushProperty, "BorderStrong");
            card.IsKeyboardFocusWithinChanged += (s, e) => card.SetResourceReference(Border.BorderBrushProperty, card.IsKeyboardFocusWithin ? "Accent" : "BorderStrong");
            card.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is Border || e.OriginalSource is Grid)
                    _input.Focus();
            };

            _status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), FontSize = Ui.Caption, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            AutomationProperties.SetAutomationId(_status, UiIds.Status);

            var footer = new StackPanel { Margin = new Thickness(28, 6, 28, 12), MaxWidth = ColumnWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
            footer.Children.Add(card);
            footer.Children.Add(_status);
            SetRow(footer, 2);
            main.Children.Add(footer);

            _host.SettingsChanged += OnSettingsChanged;
            ChatTheme.Changed += OnThemeChanged;
            // Режим «авто» повторяет тему приложения: при показе вкладки сверяемся с ней ещё раз: тема приложения могла смениться, пока вкладка была скрыта.
            IsVisibleChanged += (s, e) =>
            {
                if (e.NewValue is bool visible && visible && _host.Settings.Theme == ThemeModes.Auto)
                    Post(() => ChatTheme.Apply(_host.Settings.Theme));
            };
            Loaded += (s, e) => _input.Focus();
            _record = NewRecord();
            ShowWelcome();
            UpdateHeader();
            UpdateModeButtons();
            UpdateThemeToggle();
            UpdateSendEnabled();
            RefreshList();
            SetStatus(IdleHint);
            // Узкое окно: подписи у значков под полем ввода прячем (полный текст в подсказках), чтобы ряд не ломался на два.
            SizeChanged += (s, e) => ApplyCompact();
            _scroll.SizeChanged += (s, e) => FitWelcome();
        }

        // ---- левая панель: чаты ----

        private UIElement BuildSidebar()
        {
            var panel = new DockPanel();

            var top = new StackPanel { Margin = new Thickness(12, 14, 12, 8) };
            var newChat = new Button
            {
                Content = UiKit.IconWithText("plus", "Новый чат", 15, Ui.Body, "Text"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
            };
            AutomationProperties.SetAutomationId(newChat, UiIds.NewChat);
            AutomationProperties.SetName(newChat, "Новый чат");
            newChat.Click += (s, e) => RunGuarded(StartNewChat);
            top.Children.Add(newChat);

            var searchIcon = Icons.Create("search", 14, "Faint");
            searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchIcon.Margin = new Thickness(11, 0, 0, 0);
            var searchHint = new TextBlock { Text = "Поиск по чатам", FontSize = Ui.Body, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 0, 0) }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            AutomationProperties.SetAutomationId(_chatSearch, UiIds.ChatSearch);
            AutomationProperties.SetName(_chatSearch, "Поиск по чатам");
            _chatSearch.TextChanged += (s, e) =>
            {
                searchHint.Visibility = _chatSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshList();
            };
            var searchHost = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            searchHost.Children.Add(_chatSearch);
            searchHost.Children.Add(searchIcon);
            searchHost.Children.Add(searchHint);
            top.Children.Add(searchHost);
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);

            // Внизу одна строка: «Настройки» и значок очистки. Опасное действие не равно по весу безобидному и не лежит под пальцем рядом с ним.
            var footer = new Grid { Margin = new Thickness(8, 4, 8, 10) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var settings = new Button { Content = UiKit.IconWithText("sliders", "Настройки", 15, Ui.Body, "Text"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8) }
                .Styled("GhostButton");
            AutomationProperties.SetAutomationId(settings, UiIds.Settings);
            AutomationProperties.SetName(settings, "Настройки");
            settings.Click += (s, e) => RunGuarded(() => OpenSettings(null));
            var clear = new Button { Content = Icons.Create("trash", 15, "Muted"), Width = 34, Height = 34, ToolTip = UiKit.Tip("Очистить историю…") }
                .Styled("IconButton");
            AutomationProperties.SetName(clear, "Очистить историю");
            clear.Click += (s, e) => RunGuarded(ClearHistory);
            Grid.SetColumn(clear, 1);
            footer.Children.Add(settings);
            footer.Children.Add(clear);
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(footer);

            AutomationProperties.SetAutomationId(_chatList, UiIds.ChatList);
            _chatList.Margin = new Thickness(8, 4, 8, 0);
            _chatList.SelectionChanged += OnChatSelected;
            panel.Children.Add(_chatList);

            return new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = panel }
                .Themed(Border.BackgroundProperty, "Surface").Themed(Border.BorderBrushProperty, "Border");
        }

        private static Border BuildDatabaseChip(out TextBlock text, out Ellipse dot)
        {
            dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, "Success");
            text = new TextBlock { FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center }
                .Themed(TextBlock.ForegroundProperty, "Muted");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            row.Children.Add(text);
            return new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(10, 3, 11, 3), Child = row, VerticalAlignment = VerticalAlignment.Center }
                .Themed(Border.BorderBrushProperty, "Border");
        }

        private void ToggleSidebar()
        {
            var show = _sidebarColumn.Width.Value <= 0;
            _sidebarColumn.Width = show ? new GridLength(SidebarWidth) : new GridLength(0);
            // Скрытый элемент закрывает и открытую подсказку списка: иначе она зависает над беседой.
            _sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ApplyCompact();
            // Подсказка, открытая над списком, сама не закрывается при скрытии (курсор не двигался): закрываем явно.
            if (!show)
                CloseListToolTips();
        }

        private void CloseListToolTips()
        {
            foreach (var entry in _chatList.Items)
            {
                if (entry is ListBoxItem item && item.ToolTip is ToolTip tip && tip.IsOpen)
                    tip.IsOpen = false;
            }
        }

        private void RefreshList()
        {
            _updatingList = true;
            try
            {
                _chatList.Items.Clear();
                var all = _host.History.List();
                var shown = ChatListGrouping.Filter(all, _chatSearch.Text);
                ListBoxItem selected = null;
                foreach (var group in ChatListGrouping.Group(shown, DateTime.Now))
                {
                    _chatList.Items.Add(GroupHeader(group.Title));
                    foreach (var summary in group.Chats)
                    {
                        var item = BuildListItem(summary);
                        _chatList.Items.Add(item);
                        if (_record != null && summary.Id == _record.Id)
                            selected = item;
                    }
                }
                _chatList.SelectedItem = selected;
                if (shown.Count == 0)
                {
                    var text = all.Count > 0 ? "Ничего не найдено." : _host.Settings.SaveHistory ? "Здесь появятся ваши чаты." : "История чатов выключена в настройках.";
                    var empty = new ListBoxItem
                    {
                        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6), FontSize = Ui.Small }.Themed(TextBlock.ForegroundProperty, "Faint"),
                        IsEnabled = false,
                    };
                    AutomationProperties.SetName(empty, all.Count > 0 ? "Ничего не найдено" : "Список чатов пуст");
                    _chatList.Items.Add(empty);
                }
            }
            finally
            {
                _updatingList = false;
            }
            UpdateTitle();
        }

        private static ListBoxItem GroupHeader(string title)
        {
            var item = new ListBoxItem
            {
                Content = new TextBlock { Text = title, FontSize = Ui.Caption, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 14, 8, 3) }.Themed(TextBlock.ForegroundProperty, "Faint"),
                IsHitTestVisible = false,
                Focusable = false,
            };
            AutomationProperties.SetName(item, title);
            return item;
        }

        private ListBoxItem BuildListItem(ChatSummary summary)
        {
            var title = new TextBlock { Text = summary.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = Ui.Body }.Themed(TextBlock.ForegroundProperty, "Text");
            var local = summary.UpdatedUtc.ToLocalTime();
            var when = local.Date == DateTime.Now.Date ? local.ToString("HH:mm") : local.ToString("dd.MM HH:mm");
            var sub = new TextBlock
            {
                Text = when + (string.IsNullOrWhiteSpace(summary.Model) ? "" : " · " + summary.Model),
                FontSize = Ui.Caption,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            }.Themed(TextBlock.ForegroundProperty, "Faint");
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(title);
            texts.Children.Add(sub);

            var menu = UiKit.Menu();
            menu.Items.Add(UiKit.MenuItem("Переименовать…", (s, e) => RunGuarded(() => RenameChat(summary))));
            menu.Items.Add(UiKit.MenuItem("Удалить", (s, e) => RunGuarded(() => DeleteChat(summary))));

            var more = new Button { Content = Icons.Create("dots", 15, "Muted"), Width = 26, Height = 26, Opacity = 0, VerticalAlignment = VerticalAlignment.Center, ToolTip = UiKit.Tip("Переименовать или удалить") }.Styled("IconButton");
            more.Click += (s, e) =>
            {
                menu.PlacementTarget = more;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
                e.Handled = true;
            };
            AutomationProperties.SetName(more, "Действия с чатом");

            var grid = new Grid { Margin = new Thickness(10, 7, 4, 7) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(more, 1);
            grid.Children.Add(texts);
            grid.Children.Add(more);

            var item = new ListBoxItem { Content = grid, Tag = summary.Id, ToolTip = UiKit.Tip(summary.Title), ContextMenu = menu };
            AutomationProperties.SetName(item, summary.Title); // иначе читалки экрана и автотесты видят имя типа ListBoxItem
            item.MouseEnter += (s, e) => more.Opacity = 1;
            item.MouseLeave += (s, e) => more.Opacity = item.IsSelected ? 1 : 0;
            item.Selected += (s, e) => more.Opacity = 1;
            item.Unselected += (s, e) => more.Opacity = item.IsMouseOver ? 1 : 0;
            return item;
        }

        private void UpdateTitle()
        {
            var title = _record?.Title;
            _title.Text = string.IsNullOrWhiteSpace(title) ? "Новый чат" : title;
        }

        private void OnChatSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingList || !(_chatList.SelectedItem is ListBoxItem item) || !(item.Tag is string id))
                return;
            if (_record != null && _record.Id == id)
                return;
            OpenChat(id);
        }

        private void RenameChat(ChatSummary summary)
        {
            var title = TextPrompt.Ask(OwnerWindow(), "Переименовать чат", "Название чата:", summary.Title);
            if (title == null)
                return;
            _host.History.Rename(summary.Id, title);
            if (_record != null && _record.Id == summary.Id)
                _record.Title = title;
            RefreshList();
        }

        private void DeleteChat(ChatSummary summary)
        {
            if (!ConfirmDialog.Ask(OwnerWindow(), _host.Title, "Удалить чат «" + summary.Title + "»?", "Удалить", "Отмена", danger: true))
                return;
            _host.History.Delete(summary.Id);
            if (_record != null && _record.Id == summary.Id)
                StartNewChat();
            else
                RefreshList();
        }

        private void ClearHistory()
        {
            if (_host.History.List().Count == 0)
                return;
            if (!ConfirmDialog.Ask(OwnerWindow(), _host.Title, "Удалить все сохранённые чаты? Это нельзя отменить.", "Удалить всё", "Отмена", danger: true))
                return;
            _host.History.Clear();
            StartNewChat();
        }

        // ---- открытие сохранённого чата ----

        internal void OpenChat(string id)
        {
            var record = _host.History.Load(id);
            if (record == null)
            {
                Add(MessageFactory.Error("Не удалось прочитать чат: файл повреждён или удалён."));
                RefreshList();
                return;
            }

            ResetSession();
            _record = record;
            _transcript.Children.Clear();
            _welcome = null;
            _restoring = true; // сохранённая беседа появляется сразу целиком, без поочерёдного проявления сотни элементов
            try
            {
                Render(record);
            }
            finally
            {
                _restoring = false;
            }

            var current = _host.Settings.EngineId;
            if (record.EngineId == EngineIds.BuiltIn && current == EngineIds.BuiltIn && record.AgentHistory != null)
            {
                _pendingRestore = record.AgentHistory;
            }
            else
            {
                Add(MessageFactory.Notice("Продолжение начнёт новую беседу: этот чат вёл другой агент («" + EngineIds.DisplayName(record.EngineId ?? current) + "») или контекст не сохранился."));
            }
            SetStatus("Открыт чат «" + record.Title + "».");
            UpdateTitle();
            _input.Focus();
        }

        /// <summary>Показывает сохранённую беседу так же, как она выглядела в живом чате.</summary>
        private void Render(ChatRecord record)
        {
            AssistantMessage assistant = null;
            foreach (var item in record.Items)
            {
                switch (item.Kind)
                {
                    case TranscriptKind.User:
                        assistant = null;
                        Add(MessageFactory.User(item.Text));
                        break;
                    case TranscriptKind.Thought:
                        assistant = assistant ?? AddAssistant();
                        assistant.AppendThought(item.Text);
                        break;
                    case TranscriptKind.Assistant:
                        assistant = assistant ?? AddAssistant();
                        assistant.AppendText(item.Text);
                        assistant.Complete();
                        break;
                    case TranscriptKind.Tool:
                        assistant = null;
                        Add(new ToolRow(item.Text, item.Status == "in_progress" || item.Status == "pending" ? "failed" : item.Status));
                        break;
                    case TranscriptKind.Notice:
                        Add(MessageFactory.Notice(item.Text));
                        break;
                    case TranscriptKind.Error:
                        Add(MessageFactory.Error(item.Text));
                        break;
                }
            }
            _scroll.ScrollToEnd();
        }

        private AssistantMessage AddAssistant()
        {
            var message = new AssistantMessage();
            Add(message);
            return message;
        }

        // ---- сообщения пользователя ----

        private void Send()
        {
            var typed = _input.Text.Trim();
            if (typed.Length == 0 || _busy)
                return;

            var resolved = SlashCommands.Resolve(typed, _host.Commands());
            if (resolved.Kind == SlashKind.Local)
            {
                _input.Clear();
                Add(MessageFactory.Notice(resolved.Text));
                return;
            }

            if (!EnsureSession())
                return;
            var toSend = resolved.Kind == SlashKind.Expanded ? resolved.Text : typed;
            _input.Clear();
            _assistant = null;
            RemoveWelcome();
            Add(MessageFactory.User(typed));
            _recorder.UserMessage(typed);
            RefreshList();

            var session = _session;
            Task.Run(async () =>
            {
                try
                {
                    await session.SendAsync(toSend).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _host.Log.Write("send-crashed", ex.GetType().Name + ": " + ex.Message);
                    Post(() => Add(MessageFactory.Error("Внутренняя ошибка чата: " + ex.Message)));
                }
            });
        }

        private bool EnsureSession()
        {
            if (_session != null)
                return true;
            if (!_host.ContextAllowed)
            {
                Add(MessageFactory.Error(string.Format(_host.Profile.Branding.ContextDisabledFormat, _host.Context.Name, _host.Settings.AllowedDatabases)));
                return false;
            }
            try
            {
                var settings = _host.Settings;
                _record.EngineId = settings.EngineId;
                _record.Provider = settings.EngineId == EngineIds.BuiltIn ? settings.BuiltIn.Name : EngineIds.DisplayName(settings.EngineId);
                _record.Model = settings.ModelId;

                var generation = _generation;
                var gate = new GatedSink(this, generation);
                IAgentConnection connection = null;
                _recorder = new ChatRecorder(gate, _record, _host.History,
                    () => (connection as IRestorableAgent)?.ExportHistory(), _host.Log.Write);
                connection = _host.CreateConnection(_recorder);
                if (_pendingRestore != null && connection is IRestorableAgent restorable)
                    restorable.RestoreHistory(_pendingRestore);
                _pendingRestore = null;

                _connection = connection;
                _sessionEngine = settings.EngineId;
                _session = new ChatSession(connection, _recorder, _host.Log.Write);
                return true;
            }
            catch (EngineConfigurationException ex)
            {
                _recorder = null;
                Add(MessageFactory.Error(ex.Message));
                return false;
            }
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                Send();
            }
            else if (e.Key == Key.Escape && _busy)
            {
                e.Handled = true;
                _session?.CancelTurn();
            }
        }

        private void UpdateSendEnabled() => _send.IsEnabled = !_busy && _input.Text.Trim().Length > 0;

        // ---- режим записи ----

        private void OnModeClicked(WriteMode mode)
        {
            if (_updatingMode)
                return;
            _host.Mode.Set(mode);
            _host.Log.Write("write-mode", mode.ToString());
            UpdateModeButtons();
            if (_welcome != null)
            {
                RefreshWelcome();
                return;
            }
            Add(MessageFactory.Notice(mode == WriteMode.ReadWrite
                ? _host.Profile.Branding.WriteOnNotice
                : _host.Profile.Branding.WriteOffNotice));
        }

        private void KeepModeButtons()
        {
            if (!_updatingMode)
                UpdateModeButtons();
        }

        private void OnModeChangedElsewhere(object sender, EventArgs e) => Post(UpdateModeButtons);

        private void UpdateModeButtons()
        {
            _updatingMode = true;
            try
            {
                var write = _host.Mode.Mode == WriteMode.ReadWrite;
                _modeRead.IsChecked = !write;
                _modeWrite.IsChecked = write;
            }
            finally
            {
                _updatingMode = false;
            }
        }

        // ---- провайдер, модель, настройки, тема ----

        private void OnSettingsChanged(object sender, EventArgs e) => Post(() =>
        {
            var interrupted = _busy;
            ChatTheme.Apply(_host.Settings.Theme);
            UpdateHeader();
            RefreshList();
            if (_sessionEngine != null && _sessionEngine != _host.Settings.EngineId)
            {
                StartNewChat();
                return;
            }
            // Тот же агент: беседа продолжается с новыми настройками, историю сообщений переносим в новое соединение.
            KeepHistoryAndReset();
            if (interrupted)
                Add(MessageFactory.Notice("Ответ прерван: настройки изменены. Задайте вопрос ещё раз, чат продолжится с новыми настройками."));
            RefreshWelcome();
            SetStatus("Настройки применены.");
        });

        private void OnThemeChanged(object sender, EventArgs e) => Post(UpdateThemeToggle);

        private void UpdateThemeToggle()
        {
            var mode = _host.Settings.Theme;
            var name = mode == ThemeModes.Dark ? "тёмная" : mode == ThemeModes.Light ? "светлая" : "как в " + _host.Profile.Branding.ThemeFollowName + " (" + (ChatTheme.IsDark ? "тёмная" : "светлая") + ")";
            _themeToggle.ToolTip = UiKit.Tip("Тема: " + name + ". Нажмите, чтобы переключить на " + (ChatTheme.IsDark ? "светлую" : "тёмную") + ".");
        }

        /// <summary>Пользователь выбрал модель в окне выбора: другой провайдер делает активным, модель запоминает как последнюю.</summary>
        private void OnModelPicked(string providerId, string model)
        {
            var settings = _host.Settings.Clone();
            var provider = settings.Providers.FirstOrDefault(p => p.Id == providerId) ?? settings.BuiltIn;
            settings.ActiveProviderId = provider.Id;
            settings.ModelId = model;
            provider.LastModel = model;
            _host.ApplySettings(settings);
        }

        private async Task RefreshModelsAsync()
        {
            var providerId = _host.Settings.ActiveProviderId;
            SetStatus("Запрашиваю список моделей…");
            try
            {
                var models = await Task.Run(() => _host.RefreshModelsAsync(providerId, CancellationToken.None));
                UpdateHeader();
                Add(MessageFactory.Notice("Моделей у провайдера: " + models.Count + (models.Count == 0 ? ". Введите имя модели вручную." : ". Выберите её в списке под полем ввода.")));
                SetStatus(IdleHint);
            }
            catch (AgentException ex)
            {
                Add(MessageFactory.Error(ex.Message));
                SetStatus("Список моделей получить не удалось.");
            }
        }

        private void UpdateHeader()
        {
            var settings = _host.Settings;
            var builtIn = settings.EngineId == EngineIds.BuiltIn;
            _picker.Chip.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            _engineChip.Visibility = builtIn ? Visibility.Collapsed : Visibility.Visible;
            _picker.Refresh();
            if (!builtIn)
            {
                var text = EngineIds.DisplayName(settings.EngineId);
                if (!string.IsNullOrWhiteSpace(settings.ModelId))
                    text += " · " + settings.ModelId;
                _engineText.Text = text;
                AutomationProperties.SetName(_engineChip, "Движок: " + text);
                _engineChip.ToolTip = UiKit.Tip("Внешний движок. Нажмите, чтобы открыть настройки.");
            }

            var branding = _host.Profile.Branding;
            _dbText.Text = string.IsNullOrWhiteSpace(_host.Context.Name) ? branding.ContextFallback : _host.Context.Name;
            // Точка не «горит зелёным» по умолчанию: она говорит, разрешён ли чат в этом контексте (список разрешённых проектов в настройках).
            _dbDot.SetResourceReference(Shape.FillProperty, _host.ContextAllowed ? "Success" : "Warn");
            _dbText.ToolTip = UiKit.Tip(branding.ContextLabel + ": " + _host.Context.Name + (string.IsNullOrWhiteSpace(_host.Context.Details) ? "" : " (" + _host.Context.Details + ")"));
            _accessText.Text = AccessSummary(settings);
            _accessChip.ToolTip = UiKit.Tip(AccessDetails(settings));
            AutomationProperties.SetName(_accessChip, "Доступ агента: " + _accessText.Text);
            _accessChip.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Что доступно агенту кроме приложения, одной строкой для кнопки под полем ввода.</summary>
        private string AccessSummary(ChatSettings settings)
        {
            var parts = new List<string> { _host.Profile.Branding.AccessHostName };
            if (settings.Files.Enabled && settings.Files.Folders.Any(f => !string.IsNullOrWhiteSpace(f.Path)))
                parts.Add("файлы");
            if (settings.Web.Enabled)
                parts.Add("сеть");
            var servers = settings.McpServers.Count(s => s.Enabled);
            if (servers > 0)
                parts.Add("расширения " + servers);
            return string.Join(" · ", parts);
        }

        private string AccessDetails(ChatSettings settings)
        {
            var lines = new List<string> { _host.Profile.Branding.AccessHostLine };
            var folders = settings.Files.Enabled ? settings.Files.Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList() : new List<FolderGrant>();
            lines.Add(folders.Count > 0 ? "Файлы: " + string.Join("; ", folders.Select(f => f.Path + (f.Write ? " (чтение и запись)" : " (чтение)"))) + "." : "Файлы компьютера выключены.");
            lines.Add(settings.Web.Enabled ? "Сеть включена" + (string.IsNullOrWhiteSpace(settings.Web.AllowedHosts) ? ": каждый новый узел подтверждается." : ".") : "Сеть выключена.");
            lines.Add("Нажмите, чтобы изменить доступ.");
            return string.Join("\n", lines);
        }

        private void OpenSettings(string tab)
        {
            var owner = OwnerWindow();
            var window = new SettingsWindow(_host) { Owner = owner };
            if (owner == null)
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (tab != null)
                window.ShowTab(tab);
            window.ShowDialog();
        }

        /// <summary>Окно клиента для диалогов. Вид во вкладке не всегда принадлежит Window (GetWindow возвращает null), тогда берём главное окно приложения.</summary>
        private Window OwnerWindow() => Window.GetWindow(this) ?? Application.Current?.MainWindow;

        // ---- новый чат, сброс соединения ----

        private ChatRecord NewRecord()
        {
            var settings = _host.Settings;
            return new ChatRecord
            {
                EngineId = settings.EngineId,
                Provider = settings.EngineId == EngineIds.BuiltIn ? settings.BuiltIn.Name : EngineIds.DisplayName(settings.EngineId),
                Model = settings.ModelId,
            };
        }

        private void StartNewChat()
        {
            ResetSession();
            _record = NewRecord();
            _pendingRestore = null;
            _transcript.Children.Clear();
            _welcome = null;
            ShowWelcome();
            RefreshList();
            SetStatus("Новый чат.");
            _input.Focus();
        }

        /// <summary>Закрывает соединение с агентом и забывает его: события старого соединения больше не попадают в окно.</summary>
        private void ResetSession()
        {
            _generation++;
            CancelOpenCards();
            var old = _session;
            _session = null;
            _connection = null;
            _recorder = null;
            _sessionEngine = null;
            if (old != null)
                Task.Run(() => old.Dispose());
            _assistant = null;
            _toolLines.Clear();
            _thinking = null;
            SetBusy(false);
        }

        /// <summary>Применяет новые настройки: соединение пересоздаётся при следующем сообщении, а история беседы переходит в него.</summary>
        private void KeepHistoryAndReset()
        {
            var exported = (_connection as IRestorableAgent)?.ExportHistory() ?? _pendingRestore;
            ResetSession();
            _pendingRestore = exported;
        }

        // ---- пустой экран ----

        private void ShowWelcome()
        {
            _welcome = BuildWelcome();
            _transcript.Children.Add(_welcome);
            FitWelcome();
        }

        private void RemoveWelcome()
        {
            if (_welcome == null)
                return;
            _transcript.Children.Remove(_welcome);
            _welcome = null;
        }

        /// <summary>Перестраивает пустой экран после смены режима или настроек, пока беседа не началась.</summary>
        private void RefreshWelcome()
        {
            if (_welcome == null)
                return;
            var index = _transcript.Children.IndexOf(_welcome);
            if (index < 0)
                return;
            _transcript.Children.RemoveAt(index);
            _welcome = BuildWelcome();
            _transcript.Children.Insert(index, _welcome);
            FitWelcome();
        }

        /// <summary>
        /// Пустой экран: заголовок, одно предложение о том, что делает агент, и несколько готовых вопросов строками. Без значка над заголовком,
        /// без сетки одинаковых карточек и без плашек «база, модель, режим»: всё это уже видно в шапке и под полем ввода.
        /// </summary>
        private FrameworkElement BuildWelcome()
        {
            var settings = _host.Settings;
            var branding = _host.Profile.Branding;
            var root = new StackPanel { Margin = new Thickness(0, 24, 0, 56), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 560 };
            root.MaxWidth = 560;

            root.Children.Add(new TextBlock { Text = branding.WelcomeTitle, FontSize = Ui.Display, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }
                .Themed(TextBlock.ForegroundProperty, "Text"));
            root.Children.Add(new TextBlock
            {
                Text = branding.WelcomeSubtitle,
                FontSize = Ui.Message,
                LineHeight = 22,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 24),
            }.Themed(TextBlock.ForegroundProperty, "Muted"));

            if (NeedsSetup(settings))
            {
                var setupText = new TextBlock { Text = "Перед первым вопросом укажите провайдера и модель: адрес API, ключ и имя модели.", TextWrapping = TextWrapping.Wrap, FontSize = Ui.Body, VerticalAlignment = VerticalAlignment.Center }
                    .Themed(TextBlock.ForegroundProperty, "Text");
                var setupButton = new Button { Content = "Открыть настройки", Margin = new Thickness(14, 0, 0, 0) }.Styled("PrimaryButton");
                setupButton.Click += (s, e) => RunGuarded(() => OpenSettings("model"));
                var setupRow = new DockPanel();
                DockPanel.SetDock(setupButton, Dock.Right);
                setupRow.Children.Add(setupButton);
                setupRow.Children.Add(setupText);
                root.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RadiusPanel), Padding = new Thickness(16, 12, 14, 12), Margin = new Thickness(0, 0, 0, 20), Child = setupRow }
                    .Themed(Border.BackgroundProperty, "WarnSoft"));
            }

            if (branding.Suggestions.Count > 0)
            {
                var list = new StackPanel { Margin = new Thickness(-12, 0, -12, 0) };
                foreach (var suggestion in branding.Suggestions)
                    list.Children.Add(Suggestion(suggestion.Title, suggestion.Subtitle, suggestion.Prompt, suggestion.SendNow));
                root.Children.Add(list);
            }

            var note = new List<string>
            {
                "Данные, которые запрашивает агент, уходят выбранной модели: " + Destination(settings) + ".",
                branding.WriteConfirmationNote,
            };
            var extras = settings.EngineId == EngineIds.BuiltIn ? AccessSummary(settings) : null;
            if (extras != null && extras != branding.AccessHostName)
                note.Add("Дополнительный доступ: " + extras.Replace(branding.AccessHostName + " · ", "") + ".");
            if (!_host.ContextAllowed)
                root.Children.Add(MessageFactory.Error(string.Format(branding.ContextDisabledFormat, _host.Context.Name, settings.AllowedDatabases)));
            root.Children.Add(new TextBlock { Text = string.Join(" ", note), FontSize = Ui.Small, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 24, 0, 0) }
                .Themed(TextBlock.ForegroundProperty, "Faint"));
            return root;
        }

        /// <summary>Растягивает пустой экран на высоту видимой области, чтобы его содержимое стояло по центру, а не прижималось к верху.</summary>
        private void FitWelcome()
        {
            if (_welcome == null)
                return;
            _welcome.MinHeight = Math.Max(0, _scroll.ViewportHeight - _transcript.Margin.Top - _transcript.Margin.Bottom);
        }

        private Button Suggestion(string title, string description, string prompt, bool sendNow)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontSize = Ui.Body, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }.Themed(TextBlock.ForegroundProperty, "Text"));
            text.Children.Add(new TextBlock { Text = description, FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }.Themed(TextBlock.ForegroundProperty, "Muted"));
            var arrow = Icons.Create("chevronRight", 13, "Faint");
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(12, 0, 0, 0);
            var row = new DockPanel();
            DockPanel.SetDock(arrow, Dock.Right);
            row.Children.Add(arrow);
            row.Children.Add(text);
            var button = new Button { Content = row, Margin = new Thickness(0, 1, 0, 1) }.Styled("SuggestionButton");
            AutomationProperties.SetAutomationId(button, UiIds.Suggestion);
            AutomationProperties.SetName(button, title);
            button.Click += (s, e) =>
            {
                _input.Text = prompt;
                _input.CaretIndex = _input.Text.Length;
                _input.Focus();
                if (sendNow)
                    Send();
            };
            return button;
        }

        private static bool NeedsSetup(ChatSettings settings) =>
            settings.EngineId == EngineIds.BuiltIn && (string.IsNullOrWhiteSpace(settings.BuiltIn.BaseUrl) || string.IsNullOrWhiteSpace(settings.ModelId));

        private static string Destination(ChatSettings settings)
        {
            if (settings.EngineId == EngineIds.BuiltIn)
                return Uri.TryCreate(settings.BuiltIn.BaseUrl, UriKind.Absolute, out var uri) ? uri.Host : "адрес API не задан";
            return "через движок «" + EngineIds.DisplayName(settings.EngineId) + "» к провайдеру, указанному в его настройках";
        }

        // ---- IChatSink: события агента из фоновых потоков (через GatedSink) ----

        private void OnState(ChatState state, string detail) => Post(() =>
        {
            switch (state)
            {
                case ChatState.Starting:
                    SetBusy(true);
                    SetStatus("Запуск: " + detail + "…");
                    break;
                case ChatState.Busy:
                    SetBusy(true);
                    SetStatus("Агент отвечает… Esc — остановить");
                    break;
                case ChatState.Failed:
                    SetBusy(false);
                    SetStatus("Агент недоступен. Исправьте настройки или повторите сообщение.");
                    break;
                case ChatState.Stopped:
                    SetBusy(false);
                    break;
                default:
                    SetBusy(false);
                    SetStatus(IdleHint);
                    break;
            }
        });

        private void OnAssistantText(string chunk) => Post(() =>
        {
            CurrentAssistant().AppendText(chunk);
            UpdateThinking();
            ScrollToEndIfAtBottom();
        });

        private void OnAssistantThought(string chunk) => Post(() => CurrentAssistant().AppendThought(chunk));

        private void OnToolActivity(string id, string title, string status) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null; // следующий текст ответа идёт новым блоком под вызовом инструмента
            if (!_toolLines.TryGetValue(id, out var line))
            {
                line = new ToolRow(title, status);
                _toolLines[id] = line;
                Add(line);
            }
            else
            {
                line.Update(string.IsNullOrWhiteSpace(title) ? line.Label : title, status);
            }
        });

        private void OnTurnFinished(string stopReason) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null;
            var notice = ChatTexts.StopNotice(stopReason);
            if (notice != null)
                Add(MessageFactory.Notice(notice));
            RefreshList();
        });

        private void OnError(string message) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null;
            Add(MessageFactory.Error(message));
            RefreshList();
        });

        private void OnNotice(string message) => Post(() => Add(MessageFactory.Notice(message)));

        /// <summary>Приёмник событий одного соединения: после сброса соединения его события в окно уже не попадают.</summary>
        private sealed class GatedSink : IChatSink
        {
            private readonly ChatView _view;
            private readonly int _generation;

            public GatedSink(ChatView view, int generation)
            {
                _view = view;
                _generation = generation;
            }

            private bool Live => _view._generation == _generation;

            public void StateChanged(ChatState state, string detail)
            {
                if (Live)
                    _view.OnState(state, detail);
            }

            public void AssistantText(string chunk)
            {
                if (Live)
                    _view.OnAssistantText(chunk);
            }

            public void AssistantThought(string chunk)
            {
                if (Live)
                    _view.OnAssistantThought(chunk);
            }

            public void ToolActivity(string id, string title, string status)
            {
                if (Live)
                    _view.OnToolActivity(id, title, status);
            }

            public void TurnFinished(string stopReason)
            {
                if (Live)
                    _view.OnTurnFinished(stopReason);
            }

            public void Error(string message)
            {
                if (Live)
                    _view.OnError(message);
            }

            public void Notice(string message)
            {
                if (Live)
                    _view.OnNotice(message);
            }

            public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
                Live ? _view.AskPermissionAsync(request, cancellation) : Task.FromResult<string>(null);
        }

        /// <summary>Вопрос внешнего движка о разрешении. Для настроенных нами движков он приходит только если включено двойное подтверждение или запрошено что-то необычное.</summary>
        private async Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>();
                if (!string.IsNullOrWhiteSpace(request.Kind))
                    lines.Add("Тип: " + request.Kind);
                if (!string.IsNullOrWhiteSpace(request.RawInput))
                    lines.Add(request.RawInput.Length > 600 ? request.RawInput.Substring(0, 600) + "…" : request.RawInput);
                var buttons = request.Options.Select((o, i) => new CardButton(string.IsNullOrWhiteSpace(o.Name) ? o.OptionId : o.Name, UiIds.PermissionPrefix + i)).ToList();
                var created = new DecisionCard("Движок «" + (request.Title ?? "инструмент") + "» просит разрешение", lines, buttons, "Accent");
                AddCard(created);
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, "отменено"))))
            {
                var index = await card.Result.ConfigureAwait(false);
                return index >= 0 && index < request.Options.Length ? request.Options[index].OptionId : null;
            }
        }

        /// <summary>Карточка подтверждения записи в приложении, на диск или вызова расширения. Показывается всегда, какой бы агент ни работал: это граница безопасности.</summary>
        public async Task<ConfirmationDecision> RequestConfirmationAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>(request.Lines ?? new string[0])
                {
                    "Ожидает вашего решения до " + DateTime.Now.Add(timeout).ToString("HH:mm:ss") + ".",
                };
                var created = new DecisionCard("Агент просит: " + request.Title, lines,
                    new[] { new CardButton("Подтвердить", UiIds.Approve), new CardButton("Отклонить", UiIds.Reject) }, "Warn", approveIndex: 0, subject: request.Title);
                AddCard(created);
                SetStatus("Ожидается ваше решение.");
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, "отменено"))))
            {
                var finished = await Task.WhenAny(card.Result, Task.Delay(timeout)).ConfigureAwait(false);
                if (finished != card.Result)
                {
                    Post(() => card.Resolve(-1, "время ожидания вышло"));
                    return ConfirmationDecision.TimedOut;
                }
                var index = await card.Result.ConfigureAwait(false);
                if (index == 0)
                    return ConfirmationDecision.Approved;
                if (index == 1)
                    return ConfirmationDecision.Rejected;
                return cancellation.IsCancellationRequested || Volatile.Read(ref _disposed) == 1 ? ConfirmationDecision.Cancelled : ConfirmationDecision.TimedOut;
            }
        }

        // ---- вспомогательное ----

        private AssistantMessage CurrentAssistant()
        {
            if (_assistant == null)
            {
                _assistant = new AssistantMessage();
                Add(_assistant);
            }
            return _assistant;
        }

        private void AddCard(DecisionCard card)
        {
            _openCards.Add(card);
            _ = card.Result.ContinueWith(_ => Post(() =>
            {
                _openCards.Remove(card);
                UpdateThinking();
            }));
            Add(card);
        }

        private void CancelOpenCards()
        {
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, "отменено");
            _openCards.Clear();
        }

        private void Add(UIElement element)
        {
            var atBottom = IsAtBottom();
            if (_thinking != null)
                _transcript.Children.Remove(_thinking);
            _transcript.Children.Add(element);
            if (!_restoring)
                Ui.Appear(element);
            UpdateThinking();
            if (atBottom)
                _scroll.ScrollToEnd();
        }

        /// <summary>Узкое окно: подписи под полем ввода сворачиваются до значков, полный текст остаётся в подсказках.</summary>
        private void ApplyCompact()
        {
            var compact = ActualWidth - (_sidebar.Visibility == Visibility.Visible ? SidebarWidth : 0) < 640;
            _accessText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _picker.Compact(compact);
        }

        /// <summary>Мигающие точки под беседой, пока агент работает, а текста ответа ещё нет и вопроса к пользователю нет.</summary>
        private void UpdateThinking()
        {
            if (_thinking != null)
                _transcript.Children.Remove(_thinking);
            var last = _transcript.Children.Cast<UIElement>().LastOrDefault();
            var answering = last is AssistantMessage message && message.Text.Length > 0;
            var asking = last is DecisionCard card && !card.Result.IsCompleted;
            if (!_busy || answering || asking)
            {
                _thinking = null;
                return;
            }
            _thinking = new ThinkingDots();
            _transcript.Children.Add(_thinking);
        }

        private void OnTranscriptWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                return;
            var lines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3; // -1 в настройке Windows значит «страница за щелчок»: берём обычные 3 строки
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta / 120.0 * lines * 16);
            e.Handled = true;
        }

        private bool IsAtBottom() => _scroll.ScrollableHeight - _scroll.VerticalOffset < 40;

        private void ScrollToEndIfAtBottom()
        {
            if (IsAtBottom())
                _ui.BeginInvoke(new Action(_scroll.ScrollToEnd), DispatcherPriority.Background);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            _stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            _picker.Chip.IsEnabled = !busy;
            if (!busy)
                _picker.Close();
            UpdateSendEnabled();
            UpdateThinking();
        }

        private void SetStatus(string text) => _status.Text = text;

        private void Post(Action action)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return;
            if (_ui.CheckAccess())
                RunGuarded(action);
            else
                _ui.BeginInvoke(new Action(() => RunGuarded(action)));
        }

        /// <summary>Исключение в обработчике события чата не должно уходить в Dispatcher клиента: оно могло бы закрыть вкладку или уронить клиент. Записываем его в журнал.</summary>
        private void RunGuarded(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _host.Log.Write("ui-exception", new { type = ex.GetType().Name, ex.Message, stack = ex.StackTrace });
            }
        }

        // ---- для снимков интерфейса (UiPreview) ----

        /// <summary>Показывает, будто агент работает: кнопка «Стоп» и мигающие точки.</summary>
        internal void PreviewBusy() => SetBusy(true);

        /// <summary>Содержимое окна выбора модели для снимка.</summary>
        internal FrameworkElement PreviewModelPicker() => _picker.TakePanelForPreview();

        internal void PreviewAdd(UIElement element) => Add(element);

        internal void PreviewSetInput(string text) => _input.Text = text;

        /// <summary>Перерисовывает список чатов, чтобы открытый чат был в нём выбран (в живом окне это делает сам выбор пользователя).</summary>
        internal void PreviewRefreshList() => RefreshList();

        /// <summary>Прокручивает беседу к началу (для снимка ответа целиком).</summary>
        internal void PreviewScrollTop() => _scroll.ScrollToHome();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            _host.SettingsChanged -= OnSettingsChanged;
            _host.Mode.Changed -= OnModeChangedElsewhere;
            ChatTheme.Changed -= OnThemeChanged;
            var session = _session;
            _session = null;
            session?.Dispose();
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, "отменено");
        }
    }
}
