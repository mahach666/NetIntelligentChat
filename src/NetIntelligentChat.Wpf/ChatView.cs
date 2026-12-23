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
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// The chat tab: on the left the chat list with search, on the right the conversation in a central column, below the input box as one card
    /// with the model picker, the write mode and the agent's access. The look (light and dark theme) is set by <see cref="ChatTheme"/>.
    /// The layout is built in code (no XAML) so that the project builds and can be checked in any environment.
    /// Agent events arrive from background threads and are moved to the UI thread by the Post method.
    /// </summary>
    public sealed partial class ChatView : Grid, IDisposable
    {
        private const double SidebarWidth = 260;
        // The conversation column: at 14 px it is about 90 characters per line, beyond that the eye loses the start of the next one. We do not stretch it wider.
        private const double ColumnWidth = 760;

        /// <summary>The hint under the input box while the chat is idle: more useful than "Ready".</summary>
        private static string IdleHint => Loc.T("Enter to send, Shift+Enter for a new line");

        private readonly ChatHost _host;
        private readonly Dispatcher _ui;
        private readonly ColumnDefinition _sidebarColumn = new ColumnDefinition { Width = new GridLength(SidebarWidth) };
        private FrameworkElement _sidebar;
        private Button _sidebarToggle;
        private Border _sidebarScrim;
        private Grid _header;
        private StackPanel _footer;
        private FrameworkElement _accessIcon;
        private SettingsWindow _settingsWindow;
        private FrameworkElement _settingsCover;
        // The shell root is inside an AdornerDecorator: the adorner layer (the focus ring) is needed even when the host shows the tab without one.
        private Grid _shell;
        /// <summary>Below this window width the chat list takes no space but opens over the conversation.</summary>
        private const double SidebarOverlayBelow = 720;
        /// <summary>The user's choice for a wide window; the list opened over the conversation in a narrow one does not change it.</summary>
        private bool _sidebarDocked = true;
        private bool _sidebarOverlay;
        private ListBox _chatList;
        private TextBox _chatSearch;
        private readonly StackPanel _transcript = new StackPanel { Margin = new Thickness(28, 8, 28, 20), MaxWidth = ColumnWidth };
        private ScrollViewer _scroll;
        private TextBox _input;
        private TextBlock _inputHint;
        private Button _send;
        private Button _stop;
        private ChoiceMenu _modeMenu;
        private ChoiceMenu _effortMenu;
        private ModelPicker _picker;
        private Button _engineChip;
        private TextBlock _engineText;
        private Button _accessChip;
        private TextBlock _accessText;
        private TextBlock _title;
        private TextBlock _dbText;
        private Ellipse _dbDot;
        private Button _themeToggle;
        private TextBlock _status;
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
        private IReadOnlyList<KeyValuePair<string, string>> _installedEngines = new KeyValuePair<string, string>[0];
        private ThinkingDots _thinking;
        private bool _busy;
        private bool _preparing;
        private bool _updatingList;
        private bool _restoring;
        private int _generation;
        private int _disposed;
        private string _builtLanguage;
        private bool _statusIdle;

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
            // 1 px lines stay crisp at 125% and 150% screen scale instead of blurring over two pixels.
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            host.Mode.Changed += OnModeChangedElsewhere;
            host.EffortChanged += OnEffortChangedElsewhere;
            host.EngineReleasing += OnEngineReleasing;
            host.AccessChanged += OnAccessChangedElsewhere;
            InstallDropHandlers();
            BuildUi();

            _host.SettingsChanged += OnSettingsChanged;
            ChatTheme.Changed += OnThemeChanged;
            // The "auto" mode follows the application's theme: when the tab is shown, check it again: the application's theme could have changed while the tab was hidden.
            IsVisibleChanged += (s, e) =>
            {
                if (e.NewValue is bool visible && visible && _host.Settings.Theme == ThemeModes.Auto)
                    Post(() => ChatTheme.Apply(_host.Settings.Theme));
            };
            Loaded += (s, e) => _input.Focus();
            _record = NewRecord();
            UpdateGoal();
            ShowWelcome();
            UpdateHeader();
            UpdateModeMenu();
            UpdateEffortMenu();
            UpdateThemeToggle();
            UpdateSendEnabled();
            RefreshList();
            SetStatus(IdleHint);
            // A narrow window: hide the captions of the icons under the input box (the full text is in the tooltips) so that the row does not break into two.
            SizeChanged += (s, e) =>
            {
                ApplySidebar();
                ApplyCompact();
            };
        }

        /// <summary>
        /// Builds the whole chat shell (the list, the header, the input box). Called from the constructor and when the language changes:
        /// button and tooltip texts are taken at build time, so it is simpler to rebuild the shell than to update every element.
        /// The conversation (_transcript), the typed text and the list width are carried over.
        /// </summary>
        private void BuildUi()
        {
            _builtLanguage = Loc.Language;
            if (_scroll != null)
                _scroll.Content = null;
            Children.Clear();
            ColumnDefinitions.Clear();
            _shell?.ColumnDefinitions.Clear(); // _sidebarColumn lives between shell builds and cannot be listed in two tables
            _shell = new Grid();
            Children.Add(new AdornerDecorator { Child = _shell, IsEnabled = _settingsCover == null });
            if (_settingsCover != null)
                Children.Add(_settingsCover);
            _chatList = new ListBox();
            _chatSearch = new TextBox { Padding = new Thickness(32, 7, 10, 7), FontSize = 13 };
            _shell.ColumnDefinitions.Add(_sidebarColumn);
            _shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // One button shows and hides the chat list. It belongs to the shell, not to the header or the list, so it stays under the cursor in every state.
            _sidebarToggle = new Button
            {
                Content = Icons.Create("sidebar", 17, "Muted"),
                ToolTip = UiKit.Tip(Loc.T("Show or hide the chat list")),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10, 9, 0, 0),
            }.Styled("IconButton");
            AutomationProperties.SetAutomationId(_sidebarToggle, UiIds.Sidebar);
            AutomationProperties.SetName(_sidebarToggle, Loc.T("Chat list"));
            _sidebarToggle.Click += (s, e) => ToggleSidebar();
            SetColumnSpan(_sidebarToggle, 2);
            Panel.SetZIndex(_sidebarToggle, 20);
            _shell.Children.Add(_sidebarToggle);

            // Under the list opened over the conversation: shows that the conversation is behind it and closes the list with a click.
            _sidebarScrim = new Border { Background = Brushes.Black, Opacity = 0.3, Visibility = Visibility.Collapsed };
            _sidebarScrim.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                CloseSidebarOverlay();
                _input.Focus();
            };
            SetColumnSpan(_sidebarScrim, 2);
            Panel.SetZIndex(_sidebarScrim, 5);
            _shell.Children.Add(_sidebarScrim);
            _shell.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || !_sidebarOverlay)
                    return;
                e.Handled = true;
                CloseSidebarOverlay();
                _sidebarToggle.Focus();
            };

            _sidebar = BuildSidebar();
            SetColumn(_sidebar, 0);
            Panel.SetZIndex(_sidebar, 10);
            _shell.Children.Add(_sidebar);

            var main = new Grid();
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SetColumn(main, 1);
            _shell.Children.Add(main);

            // ---- top row: the conversation title, the database and the theme (the chat list button lies over its left edge, see ApplySidebar) ----
            var top = _header = new Grid { Height = 48 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _title = new TextBlock { FontSize = Ui.Message, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 12, 0) }
                .Themed(TextBlock.ForegroundProperty, "Text");
            AutomationProperties.SetAutomationId(_title, UiIds.ChatTitle);

            var topRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dbChip = BuildDatabaseChip(out _dbText, out _dbDot);
            _themeToggle = new Button { Content = Icons.Create("theme", 16, "Muted"), Margin = new Thickness(6, 0, 0, 0) }.Styled("IconButton");
            AutomationProperties.SetAutomationId(_themeToggle, UiIds.ThemeToggle);
            AutomationProperties.SetName(_themeToggle, Loc.T("Appearance theme"));
            _themeToggle.Click += (s, e) => RunGuarded(() => _host.SetTheme(ChatTheme.NextMode()));
            _themeToggle.Visibility = _host.Profile.ShowThemeToggle ? Visibility.Visible : Visibility.Collapsed;
            topRight.Children.Add(dbChip);
            topRight.Children.Add(_themeToggle);
            SetColumn(topRight, 1);
            top.Children.Add(_title);
            top.Children.Add(topRight);
            SetRow(top, 0);
            main.Children.Add(top);

            // ---- the conversation ----
            _transcript.HorizontalAlignment = HorizontalAlignment.Stretch;
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _transcript };
            AutomationProperties.SetAutomationId(_transcript, UiIds.Transcript);
            // The wheel over answer text, a code block or a table: these elements scroll themselves (horizontally or not at all) and in WPF "eat" the event,
            // so the conversation would not scroll over them. Pass the wheel to the conversation; Shift+wheel stays with the inner element (horizontal scrolling of code).
            _scroll.PreviewMouseWheel += OnTranscriptWheel;
            SetRow(_scroll, 1);
            main.Children.Add(_scroll);

            // ---- the input box as one card: text on top, below the model, mode, access and the send button ----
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
            AutomationProperties.SetName(_input, Loc.T("Message to the agent"));
            _input.PreviewKeyDown += OnInputKeyDown;
            _input.TextChanged += (s, e) =>
            {
                _inputHint.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateSendEnabled();
            };
            _inputHint = new TextBlock { Text = _host.Profile.Branding.InputPlaceholder, FontSize = Ui.Message, IsHitTestVisible = false, Margin = new Thickness(5, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            var inputHost = new Grid();
            inputHost.Children.Add(_input);
            inputHost.Children.Add(_inputHint);

            _picker = new ModelPicker(() => _host.Settings, OnModelPicked, () => _ = RefreshModelsAsync(), () => RunGuarded(() => OpenSettings("model")));
            _engineText = new TextBlock { FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 }.Themed(TextBlock.ForegroundProperty, "Text");
            _engineChip = new Button { Content = _engineText, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            _engineChip.Click += (s, e) => RunGuarded(() => OpenSettings("model"));
            AutomationProperties.SetAutomationId(_engineChip, UiIds.Provider);

            // The access mode and the reasoning effort: the button under the input box opens a list with explanations (an icon, a name, a description, a check mark).
            _modeMenu = new ChoiceMenu(Loc.T("Mode"), new[] { "⇧", "Tab" }, Loc.T("switch"), OnModePicked);
            AutomationProperties.SetAutomationId(_modeMenu.Chip, UiIds.Mode);
            _modeMenu.Chip.Visibility = _host.Profile.ShowWriteToggle ? Visibility.Visible : Visibility.Collapsed;
            _effortMenu = new ChoiceMenu(Loc.T("Model effort"), null, null, OnEffortPicked, 360);
            AutomationProperties.SetAutomationId(_effortMenu.Chip, UiIds.Effort);
            BuildEngineControls();

            _accessText = new TextBlock { FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Muted");
            var accessRow = new StackPanel { Orientation = Orientation.Horizontal };
            var accessIcon = Icons.Create("plug", 14, "Muted");
            accessIcon.Margin = new Thickness(0, 0, 7, 0);
            accessIcon.VerticalAlignment = VerticalAlignment.Center;
            _accessIcon = accessIcon;
            accessRow.Children.Add(accessIcon);
            accessRow.Children.Add(_accessText);
            _accessChip = new Button { Content = accessRow }.Styled("ChipButton");
            AutomationProperties.SetAutomationId(_accessChip, UiIds.Access);
            _accessChip.Click += (s, e) => RunGuarded(() => OpenSettings("access"));

            _send = new Button { Content = Icons.Create("send", 16, "AccentText", 2), ToolTip = UiKit.Tip(Loc.T("Send (Enter)")) }.Styled("RoundSendButton");
            AutomationProperties.SetAutomationId(_send, UiIds.Send);
            AutomationProperties.SetName(_send, Loc.T("Send"));
            _send.Click += (s, e) => Send();
            _stop = new Button { Content = Icons.Create("stop", 14, "Text"), Visibility = Visibility.Collapsed, ToolTip = UiKit.Tip(Loc.T("Stop the answer (Esc)")) }.Styled("RoundStopButton");
            AutomationProperties.SetAutomationId(_stop, UiIds.Stop);
            AutomationProperties.SetName(_stop, Loc.T("Stop"));
            _stop.Click += (s, e) => StopAnswer();

            var toolbar = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            AddComposerActions(chips);
            chips.Children.Add(_picker.Chip);
            chips.Children.Add(_engineChip);
            chips.Children.Add(_engineModels.Chip);
            chips.Children.Add(_effortMenu.Chip);
            chips.Children.Add(_engineLimits.Chip);
            chips.Children.Add(_modeMenu.Chip);
            chips.Children.Add(_accessChip);
            var actions = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
            actions.Children.Add(_send);
            actions.Children.Add(_stop);
            SetColumn(actions, 1);
            toolbar.Children.Add(chips);
            toolbar.Children.Add(actions);
            toolbar.Children.Add(_picker.Popup);
            toolbar.Children.Add(_modeMenu.Popup);
            toolbar.Children.Add(_effortMenu.Popup);
            toolbar.Children.Add(_engineModels.Popup);
            toolbar.Children.Add(_engineLimits.Popup);

            var cardContent = new StackPanel();
            _goalPanel = new StackPanel();
            _filePanel = new WrapPanel();
            cardContent.Children.Add(_goalPanel);
            cardContent.Children.Add(_filePanel);
            cardContent.Children.Add(BuildPathInput());
            cardContent.Children.Add(inputHost);
            UpdateGoal();
            RenderFiles();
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

            var footer = _footer = new StackPanel { Margin = new Thickness(28, 6, 28, 12), MaxWidth = ColumnWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
            footer.Children.Add(card);
            footer.Children.Add(_status);
            SetRow(footer, 2);
            main.Children.Add(footer);

            _scroll.SizeChanged += (s, e) => FitWelcome();
        }

        /// <summary>The interface language changed: rebuild the shell in the new language without losing the conversation, the typed text and the chat search.</summary>
        private void Relocalize()
        {
            var text = _input.Text;
            var caret = _input.CaretIndex;
            var focused = _input.IsKeyboardFocusWithin;
            var search = _chatSearch.Text;
            var status = _status.Text;
            _picker.Close();
            _modeMenu.Close();
            _effortMenu.Close();
            _engineModels.Close();
            _engineLimits.Close();
            BuildUi();
            ApplySidebar();
            _input.Text = text;
            _input.CaretIndex = Math.Min(caret, text.Length);
            _chatSearch.Text = search;
            UpdateHeader();
            UpdateThemeToggle();
            RefreshList();
            SetBusy(_busy);
            RefreshWelcome();
            SetStatus(_statusIdle || string.IsNullOrEmpty(status) ? IdleHint : status);
            ApplyCompact();
            if (focused)
                _input.Focus();
        }

        // ---- the left panel: chats ----

        private FrameworkElement BuildSidebar()
        {
            var panel = new DockPanel();

            var top = new StackPanel { Margin = new Thickness(12, 6, 12, 8) };
            var newChat = new Button
            {
                Content = UiKit.IconWithText("plus", Loc.T("New chat"), 15, Ui.Body, "Text"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(36, 0, 0, 0), // to the right of the chat list button
            };
            AutomationProperties.SetAutomationId(newChat, UiIds.NewChat);
            AutomationProperties.SetName(newChat, Loc.T("New chat"));
            newChat.Click += (s, e) => RunGuarded(StartNewChat);

            top.Children.Add(newChat);

            var searchIcon = Icons.Create("search", 14, "Faint");
            searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchIcon.Margin = new Thickness(11, 0, 0, 0);
            var searchHint = new TextBlock { Text = Loc.T("Search chats"), FontSize = Ui.Body, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 0, 0) }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            AutomationProperties.SetAutomationId(_chatSearch, UiIds.ChatSearch);
            AutomationProperties.SetName(_chatSearch, Loc.T("Search chats"));
            _chatSearch.TextChanged += (s, e) =>
            {
                searchHint.Visibility = _chatSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshList();
            };
            var searchHost = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            searchHost.Children.Add(_chatSearch);
            searchHost.Children.Add(searchIcon);
            searchHost.Children.Add(searchHint);
            top.Children.Add(searchHost);
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);

            // One row at the bottom: "Settings" and the clear icon. A dangerous action is not equal in weight to a harmless one and does not lie under the finger next to it.
            var footer = new Grid { Margin = new Thickness(8, 4, 8, 10) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var settings = new Button { Content = UiKit.IconWithText("sliders", Loc.T("Settings"), 15, Ui.Body, "Text"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8) }
                .Styled("GhostButton");
            AutomationProperties.SetAutomationId(settings, UiIds.Settings);
            AutomationProperties.SetName(settings, Loc.T("Settings"));
            settings.Loaded += async (s, e) =>
            {
                foreach (var updates in new[] { _host.Updates, _host.EngineUpdates })
                {
                    if (updates == null || !_host.Settings.CheckHostUpdates || updates.Current != null || updates.Busy)
                        continue;
                    try { await updates.CheckAsync(false); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex) { _host.Log.Write("update-check", new { error = ex.GetType().Name }); }
                }
                UpdateEngineControls();
            };
            settings.Click += (s, e) => RunGuarded(() => OpenSettings(UpdateOffered ? "updates" : null, UpdateEngineControls));
            _settingsButton = settings;
            _updateShown = false;
            var clear = new Button { Content = Icons.Create("trash", 15, "Muted"), Width = 34, Height = 34, ToolTip = UiKit.Tip(Loc.T("Clear history…")) }
                .Styled("IconButton");
            AutomationProperties.SetName(clear, Loc.T("Clear history"));
            clear.Click += (s, e) => RunGuarded(ClearHistory);
            Grid.SetColumn(clear, 1);
            footer.Children.Add(settings);
            footer.Children.Add(clear);
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(footer);

            AutomationProperties.SetAutomationId(_chatList, UiIds.ChatList);
            _chatList.Margin = new Thickness(8, 4, 8, 0);
            _chatList.SelectionChanged += OnChatSelected;
            _chatList.PreviewKeyDown += OnChatListKeyDown;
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
            if (_sidebarOverlay)
            {
                CloseSidebarOverlay();
                return;
            }
            if (SidebarNarrow)
                _sidebarOverlay = true;
            else
                _sidebarDocked = !_sidebarDocked;
            ApplySidebar();
            if (_sidebarOverlay)
                _chatSearch.Focus();
            else if (!_sidebarDocked)
                CloseListToolTips(); // a tooltip opened over the list does not close itself when hidden (the cursor did not move)
        }

        private bool SidebarNarrow => ActualWidth > 0 && ActualWidth < SidebarOverlayBelow;

        /// <summary>
        /// Places the chat list according to the window width and the user's choice. In a wide window it stands on the left and takes a column. In a narrow one (below
        /// <see cref="SidebarOverlayBelow"/>) it is hidden by default, and the button opens it over the conversation; it closes after a chat is chosen:
        /// otherwise 200 px is left for the conversation and the answer goes one word per line. The button itself never moves.
        /// </summary>
        private void ApplySidebar()
        {
            if (_sidebar == null)
                return;
            var narrow = SidebarNarrow;
            if (!narrow)
                _sidebarOverlay = false;
            var docked = _sidebarDocked && !narrow;
            _sidebarColumn.Width = new GridLength(docked ? SidebarWidth : 0);
            _sidebar.Visibility = docked || _sidebarOverlay ? Visibility.Visible : Visibility.Collapsed;
            _sidebarScrim.Visibility = _sidebarOverlay ? Visibility.Visible : Visibility.Collapsed;
            _header.Margin = new Thickness(docked ? 14 : 40, 0, 14, 0); // without the docked list the button lies over the left edge of the header
            SetColumnSpan(_sidebar, narrow ? 2 : 1);
            _sidebar.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            _sidebar.Width = narrow ? SidebarWidth : double.NaN;
            _sidebar.Effect = _sidebarOverlay ? new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 0, Opacity = 0.28, Color = Colors.Black } : null;
            ApplyCompact();
        }

        /// <summary>The list is open over the conversation: it closes after a chat or a new chat is chosen, with Esc and with a click beside it.</summary>
        private void CloseSidebarOverlay()
        {
            if (!_sidebarOverlay)
                return;
            _sidebarOverlay = false;
            ApplySidebar();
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
                    var text = all.Count > 0 ? Loc.T("Nothing found.") : _host.Settings.SaveHistory ? Loc.T("Your chats will appear here.") : Loc.T("Chat history is turned off in Settings.");
                    var empty = new ListBoxItem
                    {
                        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6), FontSize = Ui.Small }.Themed(TextBlock.ForegroundProperty, "Faint"),
                        IsEnabled = false,
                    };
                    AutomationProperties.SetName(empty, all.Count > 0 ? Loc.T("Nothing found") : Loc.T("The chat list is empty"));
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
            menu.Items.Add(UiKit.MenuItem(Loc.T("Rename…"), (s, e) => RunGuarded(() => RenameChat(summary))));
            menu.Items.Add(UiKit.MenuItem(Loc.T("Delete"), (s, e) => RunGuarded(() => DeleteChat(summary))));

            var more = new Button { Content = Icons.Create("dots", 15, "Muted"), Width = 26, Height = 26, Opacity = 0, VerticalAlignment = VerticalAlignment.Center, ToolTip = UiKit.Tip(Loc.T("Rename or delete")) }.Styled("IconButton");
            more.Click += (s, e) =>
            {
                menu.PlacementTarget = more;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
                e.Handled = true;
            };
            AutomationProperties.SetName(more, Loc.T("Chat actions"));

            var grid = new Grid { Margin = new Thickness(10, 7, 4, 7) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(more, 1);
            grid.Children.Add(texts);
            grid.Children.Add(more);

            var item = new ListBoxItem { Content = grid, Tag = summary.Id, ToolTip = UiKit.Tip(summary.Title), ContextMenu = menu };
            AutomationProperties.SetName(item, summary.Title); // otherwise screen readers and auto-tests see the type name ListBoxItem
            item.MouseEnter += (s, e) => more.Opacity = 1;
            item.MouseLeave += (s, e) => more.Opacity = item.IsSelected ? 1 : 0;
            item.Selected += (s, e) => more.Opacity = 1;
            item.Unselected += (s, e) => more.Opacity = item.IsMouseOver ? 1 : 0;
            // A click on the row that is selected already (the open chat, or a row reached with the arrows) changes no selection.
            // Only a whole click counts: the release after a click that closed a menu comes without a press.
            var pressed = false;
            item.PreviewMouseLeftButtonDown += (s, e) => pressed = true;
            item.MouseLeave += (s, e) => pressed = false;
            item.MouseLeftButtonUp += (s, e) =>
            {
                if (pressed)
                    RunGuarded(OpenSelectedChat);
                pressed = false;
            };
            return item;
        }

        private void UpdateTitle()
        {
            var title = _record?.Title;
            _title.Text = string.IsNullOrWhiteSpace(title) ? Loc.T("New chat") : title;
        }

        private void OnChatSelected(object sender, SelectionChangedEventArgs e)
        {
            // The arrows walk along the list; opening every chat on the way would load it and take the focus out of the list. Enter opens the chosen one.
            if (_updatingList || (_chatList.IsKeyboardFocusWithin && ListNavigationKeys.Any(Keyboard.IsKeyDown)))
                return;
            OpenSelectedChat();
        }

        private static readonly Key[] ListNavigationKeys = { Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown };

        private void OnChatListKeyDown(object sender, KeyEventArgs e)
        {
            if ((e.Key != Key.Enter && e.Key != Key.Space) || !(e.OriginalSource is ListBoxItem))
                return;
            e.Handled = true;
            RunGuarded(() =>
            {
                OpenSelectedChat();
                _input.Focus();
            });
        }

        private void OpenSelectedChat()
        {
            if (!(_chatList.SelectedItem is ListBoxItem item) || !(item.Tag is string id))
                return;
            if (_record == null || _record.Id != id)
                OpenChat(id);
            CloseSidebarOverlay();
        }

        private void RenameChat(ChatSummary summary)
        {
            var title = TextPrompt.Ask(OwnerWindow(), Loc.T("Rename chat"), Loc.T("Chat name:"), summary.Title, _host.SettingsOwnerHandle);
            if (title == null)
                return;
            _host.History.Rename(summary.Id, title);
            if (_record != null && _record.Id == summary.Id)
                _record.Title = title;
            RefreshList();
        }

        private void DeleteChat(ChatSummary summary)
        {
            if (!ConfirmDialog.Ask(OwnerWindow(), _host.Title, Loc.F("Delete the chat “{0}”?", summary.Title), Loc.T("Delete"), Loc.T("Cancel"), danger: true, ownerHandle: _host.SettingsOwnerHandle))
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
            if (!ConfirmDialog.Ask(OwnerWindow(), _host.Title, Loc.T("Delete all saved chats? This cannot be undone."), Loc.T("Delete all"), Loc.T("Cancel"), danger: true, ownerHandle: _host.SettingsOwnerHandle))
                return;
            _host.History.Clear();
            StartNewChat();
        }

        // ---- opening a saved chat ----

        internal void OpenChat(string id)
        {
            var record = _host.History.Load(id);
            if (record == null)
            {
                Add(MessageFactory.Error(Loc.T("Could not read the chat: the file is damaged or deleted.")));
                RefreshList();
                return;
            }

            _host.ForgetChatAccess();
            ResetSession();
            _record = record;
            UpdateGoal();
            _transcript.Children.Clear();
            _welcome = null;
            _restoring = true; // the saved conversation appears at once as a whole, without a hundred elements fading in one by one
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
                Add(MessageFactory.Notice(Loc.F("Continuing will start a new conversation: this chat was handled by another agent (“{0}”) or its context was not saved.", EngineIds.DisplayName(record.EngineId ?? current))));
            }
            SetStatus(Loc.F("Opened the chat “{0}”.", record.Title));
            UpdateTitle();
            _input.Focus();
        }

        /// <summary>Shows a saved conversation the way it looked in the live chat.</summary>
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

        // ---- user messages ----

        private void Send(string command = null)
        {
            var typed = command ?? _input.Text.Trim();
            if (_preparing || _loadingFiles || EnteringPaths || (typed.Length == 0 && _attachments.Count == 0))
                return;
            if (_busy)
            {
                if (typed.Equals("/goal status", StringComparison.OrdinalIgnoreCase))
                {
                    GoalCommand(typed, true);
                    return;
                }
                if (typed.Equals("/goal pause", StringComparison.OrdinalIgnoreCase) && _record.Goal?.Running == true)
                {
                    _input.Clear();
                    StopAnswer();
                }
                return;
            }
            if (typed.Equals("/goal", StringComparison.OrdinalIgnoreCase) || typed.StartsWith("/goal ", StringComparison.OrdinalIgnoreCase))
            {
                GoalCommand(typed, command == null);
                return;
            }

            var resolved = SlashCommands.Resolve(typed, _host.Commands());
            if (resolved.Kind == SlashKind.Local)
            {
                _input.Clear();
                Add(MessageFactory.Notice(resolved.Text));
                return;
            }

            WithSession(() =>
            {
                var toSend = resolved.Kind == SlashKind.Expanded ? resolved.Text : typed;
                _input.Clear();
                SendTurn(typed, new ChatPrompt(toSend, _attachments), true);
            });
        }

        private void SendTurn(string typed, ChatPrompt prompt, bool includeFiles)
        {
            if (includeFiles && _attachments.Count > 0)
            {
                typed = (typed + "\n" + string.Join("\n", _attachments.Select(f => "📎 " + f.Name))).Trim();
                _attachments.Clear();
                RenderFiles();
            }
            _goalAnswer.Clear();
            SetBusy(true);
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
                    await session.SendPromptAsync(prompt).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _host.Log.Write("send-crashed", ex.GetType().Name + ": " + ex.Message);
                    Post(() =>
                    {
                        if (_session != session)
                            return;
                        PauseGoal();
                        SetBusy(false);
                        Add(MessageFactory.Error(Loc.F("Internal chat error: {0}", ex.Message)));
                    });
                }
            });
        }

        /// <summary>
        /// Goes on when there is a session. A new one first asks the application's modules for their tools: that is foreign code and may take seconds, so it happens
        /// in the background and the text in the input box waits, unchanged.
        /// </summary>
        private void WithSession(Action next)
        {
            if (_session != null || !_host.ContextAllowed || !_host.HasToolSources)
            {
                if (EnsureSession())
                    next();
                return;
            }
            var generation = _generation;
            _preparing = true;
            _input.IsReadOnly = true;
            UpdateSendEnabled();
            SetStatus(Loc.T("Checking…"));
            _host.PrepareConversationAsync().ContinueWith(_ => Post(() =>
            {
                _preparing = false;
                _input.IsReadOnly = false;
                UpdateSendEnabled();
                SetStatus(IdleHint);
                if (generation == _generation && EnsureSession())
                    next();
            }), TaskScheduler.Default);
        }

        private bool EnsureSession()
        {
            var problem = OpenSession();
            if (problem == null)
                return true;
            Add(MessageFactory.Error(problem));
            return false;
        }

        /// <summary>Returns why there can be no session; null: it is there.</summary>
        private string OpenSession()
        {
            if (_session != null)
                return null;
            if (!_host.ContextAllowed)
                return string.Format(_host.Profile.Branding.ContextDisabledFormat, _host.Context.Name, _host.Settings.AllowedDatabases);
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
                WatchEngine(connection, generation);
                _engineProblem = null;
                _sessionEngine = settings.EngineId;
                _session = new ChatSession(connection, _recorder, _host.Log.Write);
                return null;
            }
            catch (EngineConfigurationException ex)
            {
                _recorder = null;
                return ex.Message;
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
                StopAnswer();
            }
            else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Shift && _host.Profile.ShowWriteToggle)
            {
                // Shift+Tab in the input box switches the access mode in a cycle (as in the Mode list). Tab forward still moves the focus out of the box.
                e.Handled = true;
                OnModePicked(_modeMenu.Next());
            }
        }

        private void UpdateSendEnabled() => _send.IsEnabled = !_busy && !_preparing && !_loadingFiles && !EnteringPaths && (_attachments.Count > 0 || _input.Text.Trim().Length > 0);

        // ---- access mode ----

        private static AccessLevel LevelOf(string id) => id == "auto" ? AccessLevel.Auto : id == "ask" ? AccessLevel.Ask : AccessLevel.ReadOnly;

        private static string IdOf(AccessLevel level) => level == AccessLevel.Auto ? "auto" : level == AccessLevel.Ask ? "ask" : "read";

        /// <summary>The options of the Mode list: what the agent may do with the data. The "No confirmations" item exists only if it is allowed in the settings.</summary>
        private List<ChoiceOption> ModeOptions()
        {
            var options = new List<ChoiceOption>
            {
                new ChoiceOption("read", "eye", "Muted", Loc.T("Read only"),
                    Loc.T("The agent looks things up and calculates but changes nothing. Write tools are hidden from it."), UiIds.ModeRead),
                new ChoiceOption("ask", "shieldCheck", "Warn", Loc.T("Ask first"),
                    Loc.T("The agent proposes changes and you confirm each one with a card in this window."), UiIds.ModeWrite),
            };
            if (_host.UnattendedWritesAvailable)
            {
                options.Add(new ChoiceOption("auto", "bolt", "Danger", Loc.T("No confirmations"),
                    Loc.T("The agent changes data right away, with no cards. The application still asks about dangerous actions. Not saved: after a restart the chat goes back to the normal mode."), UiIds.ModeAuto));
            }
            return options;
        }

        private void OnModePicked(string id)
        {
            var level = LevelOf(id);
            if (level == _host.Mode.Level)
                return;
            _host.Mode.Set(level);
            _host.Log.Write("write-mode", level.ToString());
            UpdateModeMenu();
            if (_welcome != null)
            {
                RefreshWelcome();
                return;
            }
            var branding = _host.Profile.Branding;
            Add(MessageFactory.Notice(level == AccessLevel.Auto
                ? Loc.T("“No confirmations” mode: the agent changes data right away and no cards are shown (the application still asks about dangerous actions). Switch back in the Mode list or with Shift+Tab.")
                : level == AccessLevel.Ask ? Loc.T(branding.WriteOnNotice) : Loc.T(branding.WriteOffNotice)));
        }

        private void OnModeChangedElsewhere(object sender, EventArgs e) => Post(UpdateModeMenu);

        private void UpdateModeMenu()
        {
            // "No confirmations" was selected and the item was removed from the settings: go back to confirmation, otherwise the button would show a mode that is not in the list.
            if (_host.Mode.Level == AccessLevel.Auto && !_host.UnattendedWritesAvailable)
                _host.Mode.Set(AccessLevel.Ask);
            var level = _host.Mode.Level;
            var options = ModeOptions();
            _modeMenu.SetOptions(options, IdOf(level));
            var current = options.First(o => o.Id == IdOf(level));
            var hotkey = Loc.T("Shift+Tab switches the mode.");
            _modeMenu.Describe(Loc.T("Access mode") + ": " + current.Title, Loc.T("Access mode") + ": " + current.Title + ". " + current.Description + " " + hotkey);
        }

        // ---- the model's reasoning ----

        private List<ChoiceOption> EffortOptions() => new List<ChoiceOption>
        {
            new ChoiceOption(ReasoningEffort.Auto, "gauge", "Muted", ReasoningEffort.Title(ReasoningEffort.Auto), Loc.T("Left to the model or provider: the parameter is not sent.")),
            new ChoiceOption(ReasoningEffort.Low, "gauge", "Muted", ReasoningEffort.Title(ReasoningEffort.Low), Loc.T("Faster and cheaper: the model reasons briefly.")),
            new ChoiceOption(ReasoningEffort.Medium, "gauge", "Muted", ReasoningEffort.Title(ReasoningEffort.Medium), Loc.T("A balance of speed and quality.")),
            new ChoiceOption(ReasoningEffort.High, "gauge", "Accent", ReasoningEffort.Title(ReasoningEffort.High), Loc.T("Slower and costlier: for hard questions and data analysis.")),
            new ChoiceOption(ReasoningEffort.Max, "gauge", "Accent", ReasoningEffort.Title(ReasoningEffort.Max), Loc.T("The longest reasoning. Not every model accepts it.")),
        };

        private void OnEffortPicked(string effort)
        {
            if (External)
            {
                ChooseForEngine(null, effort);
                return;
            }
            var settings = _host.Settings;
            _host.SetEffort(settings.BuiltIn.Id, settings.ModelId, effort);
            SetStatus(effort.Length == 0
                ? Loc.T("Effort: auto (the parameter is not sent).")
                : Loc.F("Effort: {0}. It applies to the next answer.", EffortOptions().First(o => o.Id == effort).Title.ToLowerInvariant()));
        }

        private void OnEffortChangedElsewhere(object sender, EventArgs e) => Post(UpdateEffortMenu);

        /// <summary>
        /// The reasoning button is only for the built-in agent and only where choosing makes sense: the model looks like a reasoning one, a choice was already made
        /// or the user turned on the display for all models. External engines tell their efforts themselves (<see cref="UpdateEngineEffort"/>).
        /// </summary>
        private void UpdateEffortMenu()
        {
            if (External)
                return;
            _effortMenu.SetNote("");
            var settings = _host.Settings;
            var model = (settings.ModelId ?? "").Trim();
            var chosen = settings.GetEffort(settings.BuiltIn.Id, model);
            var show = model.Length > 0 && (settings.AlwaysShowEffort || chosen.Length > 0 || ReasoningEffort.Likely(model));
            _effortMenu.Chip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            var options = EffortOptions();
            _effortMenu.SetOptions(options, chosen);
            var current = options.First(o => o.Id == chosen);
            var label = Loc.T("Effort") + ": " + current.Title.ToLowerInvariant();
            _effortMenu.Describe(label, Loc.T("How much the model “thinks” before answering (effort). Not every model or provider honours it: if the provider rejects it, the chat sends the request without it.") + " " + current.Description, label);
        }

        // ---- provider, model, settings, theme ----

        private void OnSettingsChanged(object sender, EventArgs e) => Post(() =>
        {
            var interrupted = _busy;
            ChatTheme.Apply(_host.Settings.Theme);
            if (_builtLanguage != Loc.Language)
                Relocalize();
            UpdateHeader();
            RefreshList();
            if (_sessionEngine != null && _sessionEngine != _host.Settings.EngineId)
            {
                StartNewChat();
                return;
            }
            // The same agent: the conversation continues with the new settings, the message history is carried over to the new connection.
            KeepHistoryAndReset();
            if (interrupted)
                Add(MessageFactory.Notice(Loc.T("The answer was interrupted because the settings changed. Ask again and the chat will continue with the new settings.")));
            RefreshWelcome();
            SetStatus(Loc.T("Settings applied."));
        });

        /// <summary>The user pressed “Always allow” on a card: the settings were saved without restarting the chat; only the access button changes.</summary>
        private void OnAccessChangedElsewhere(object sender, EventArgs e) => Post(UpdateHeader);

        private void OnThemeChanged(object sender, EventArgs e) => Post(UpdateThemeToggle);

        private void UpdateThemeToggle()
        {
            var mode = _host.Settings.Theme;
            var name = mode == ThemeModes.Dark ? Loc.T("dark") : mode == ThemeModes.Light ? Loc.T("light") : Loc.F("like {0} ({1})", _host.Profile.Branding.ThemeFollowName, ChatTheme.IsDark ? Loc.T("dark") : Loc.T("light"));
            _themeToggle.ToolTip = UiKit.Tip(ChatTheme.IsDark
                ? Loc.F("Theme: {0}. Click to switch to the light theme.", name)
                : Loc.F("Theme: {0}. Click to switch to the dark theme.", name));
        }

        /// <summary>The user chose a model in the picker: another provider becomes active, the model is remembered as the last one.</summary>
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
            SetStatus(Loc.T("Requesting the model list…"));
            try
            {
                var models = await Task.Run(() => _host.RefreshModelsAsync(providerId, CancellationToken.None));
                UpdateHeader();
                Add(MessageFactory.Notice(Loc.F("Models at the provider: {0}.", models.Count) + " " + (models.Count == 0 ? Loc.T("Enter the model name by hand.") : Loc.T("Pick it in the list under the input box."))));
                SetStatus(IdleHint);
            }
            catch (AgentException ex)
            {
                Add(MessageFactory.Error(ex.Message));
                SetStatus(Loc.T("Could not get the model list."));
            }
        }

        private void UpdateHeader()
        {
            var settings = _host.Settings;
            var builtIn = settings.EngineId == EngineIds.BuiltIn;
            _picker.Chip.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
            _engineChip.Visibility = builtIn ? Visibility.Collapsed : Visibility.Visible;
            _picker.Refresh();
            UpdateModeMenu();
            UpdateEffortMenu();
            UpdateEngineControls();
            if (!builtIn)
            {
                var text = EngineIds.DisplayName(settings.EngineId);
                _engineText.Text = text;
                AutomationProperties.SetName(_engineChip, Loc.F("Engine: {0}", text));
                _engineChip.ToolTip = UiKit.Tip(Loc.T("External engine. Click to open Settings."));
            }

            var branding = _host.Profile.Branding;
            _dbText.Text = string.IsNullOrWhiteSpace(_host.Context.Name) ? branding.ContextFallback : _host.Context.Name;
            // The dot does not "glow green" by default: it says whether the chat is allowed in this context (the list of allowed projects in the settings).
            _dbDot.SetResourceReference(Shape.FillProperty, _host.ContextAllowed ? "Success" : "Warn");
            _dbText.ToolTip = UiKit.Tip(branding.ContextLabel + ": " + _host.Context.Name + (string.IsNullOrWhiteSpace(_host.Context.Details) ? "" : " (" + _host.Context.Details + ")"));
            _accessText.Text = AccessSummary(settings);
            _accessChip.ToolTip = UiKit.Tip(AccessDetails(settings));
            AutomationProperties.SetName(_accessChip, Loc.F("Agent access: {0}", _accessText.Text));
            _accessChip.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>What is available to the agent besides the application, in one line for the button under the input box.</summary>
        private string AccessSummary(ChatSettings settings)
        {
            var parts = new List<string> { _host.Profile.Branding.AccessHostName };
            if (settings.Files.Enabled)
                parts.Add(Loc.T("files"));
            if (settings.Web.Enabled)
                parts.Add(Loc.T("network"));
            var servers = settings.McpServers.Count(s => s.Enabled);
            if (servers > 0)
                parts.Add(Loc.F("extensions {0}", servers));
            return string.Join(" · ", parts);
        }

        private string AccessDetails(ChatSettings settings)
        {
            var lines = new List<string> { _host.Profile.Branding.AccessHostLine };
            var folders = settings.Files.Enabled ? settings.Files.Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList() : new List<FolderGrant>();
            var listed = string.Join("; ", folders.Select(f => f.Write ? Loc.F("{0} (read and write)", f.Path) : Loc.F("{0} (read)", f.Path)));
            if (!settings.Files.Enabled)
                lines.Add(Loc.T("Computer files are turned off."));
            else if (settings.Files.ReadAnywhere)
                lines.Add(folders.Count > 0 ? Loc.F("Files: any folder (read); {0}.", listed) : Loc.T("Files: any folder (read)."));
            else if (folders.Count > 0)
                lines.Add(Loc.F("Files: {0}.", listed));
            else
                lines.Add(Loc.T("Computer files are on, no folder is allowed yet: the agent will ask you."));
            lines.Add(!settings.Web.Enabled ? Loc.T("Network is off.")
                : settings.Web.AllowAllHosts ? Loc.T("Network is on: any host without asking.")
                : string.IsNullOrWhiteSpace(settings.Web.AllowedHosts) ? Loc.T("Network is on: every new host needs your confirmation.") : Loc.T("Network is on."));
            lines.Add(Loc.T("Click to change access."));
            return string.Join("\n", lines);
        }

        private void OpenSettings(string tab, Action closed = null)
        {
            if (_settingsWindow != null)
            {
                if (tab != null)
                    _settingsWindow.ShowTab(tab);
                _settingsWindow.Activate();
                return;
            }
            var window = new SettingsWindow(_host);
            if (closed != null)
                window.Closed += (s, e) => RunGuarded(closed);
            if (_host.SettingsOwnerHandle == IntPtr.Zero)
            {
                window.Owner = OwnerWindow();
                if (window.Owner == null)
                    window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            if (tab != null)
                window.ShowTab(tab);
            if (_host.SettingsOwnerHandle == IntPtr.Zero)
                window.ShowDialog();
            else
                ShowSettingsBesideHost(window);
        }

        internal bool SettingsOpen => _settingsWindow != null;

        /// <summary>
        /// A native host keeps working while the settings are open: a modal window would block all of it. Only the chat is covered, because the settings
        /// window edits a copy of the settings and saving it would undo a model or access change made in the chat meanwhile.
        /// </summary>
        private void ShowSettingsBesideHost(SettingsWindow window)
        {
            void Uncover()
            {
                Children.Remove(_settingsCover);
                _settingsCover = null;
                _settingsWindow = null;
                Children[0].IsEnabled = true;
            }
            window.Closed += (s, e) =>
            {
                Uncover();
                if (Volatile.Read(ref _disposed) == 0)
                    _input.Focus();
            };
            _settingsWindow = window;
            _settingsCover = BuildSettingsCover(window);
            Children[0].IsEnabled = false;
            Children.Add(_settingsCover);
            try
            {
                window.Show();
            }
            catch
            {
                Uncover();
                throw;
            }
        }

        private static FrameworkElement BuildSettingsCover(Window window)
        {
            var show = new Button { Content = Loc.T("Show settings"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) }.Styled("PrimaryButton");
            AutomationProperties.SetAutomationId(show, UiIds.ShowSettings);
            // Revit takes the activation back when it finishes handling a click in its pane, so the window is activated after that.
            show.Click += (s, e) => window.Dispatcher.BeginInvoke(new Action(() => window.Activate()), DispatcherPriority.Background);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), MaxWidth = 360 };
            text.Children.Add(new TextBlock { Text = Loc.T("The settings are open in a separate window. Close it to continue the chat."), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = Ui.Message }
                .Themed(TextBlock.ForegroundProperty, "Text"));
            text.Children.Add(show);
            var cover = new Grid();
            cover.Children.Add(new Border().Themed(Border.BackgroundProperty, "Bg"));
            cover.Children.Add(text);
            return cover;
        }

        /// <summary>The host window for dialogs. The view in a tab does not always belong to a Window (GetWindow returns null), then the application's main window is used.</summary>
        private Window OwnerWindow() => Window.GetWindow(this) ?? Application.Current?.MainWindow;

        // ---- a new chat, resetting the connection ----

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
            _host.ForgetChatAccess();
            ResetSession();
            _record = NewRecord();
            UpdateGoal();
            _pendingRestore = null;
            _transcript.Children.Clear();
            _welcome = null;
            ShowWelcome();
            // After a long answer the transcript was scrolled to the bottom; the greeting of a new chat must be seen from its top.
            _scroll.ScrollToHome();
            _ui.BeginInvoke(new Action(_scroll.ScrollToHome), DispatcherPriority.Background);
            RefreshList();
            SetStatus(Loc.T("New chat."));
            CloseSidebarOverlay();
            _input.Focus();
        }

        /// <summary>Closes the connection to the agent and forgets it: events of the old connection no longer reach the window.</summary>
        private void ResetSession()
        {
            _generation++;
            ClosePathInput();
            PauseGoal();
            _loadingFiles = false;
            _attachments.Clear();
            RenderFiles();
            CancelOpenCards();
            var old = _session;
            _session = null;
            _connection = null;
            _recorder = null;
            _sessionEngine = null;
            if (old != null)
                _closing = Task.Run(() => old.Dispose());
            _assistant = null;
            _toolLines.Clear();
            // Forgetting the dots is not enough: the element stays in the transcript and blinks forever.
            HideThinking();
            SetBusy(false);
        }

        /// <summary>Applies new settings: the connection is recreated on the next message, and the conversation history moves into it.</summary>
        private void KeepHistoryAndReset()
        {
            var exported = (_connection as IRestorableAgent)?.ExportHistory() ?? _pendingRestore;
            ResetSession();
            _pendingRestore = exported;
        }

        // ---- the empty screen ----

        private void ShowWelcome()
        {
            _welcome = BuildWelcome();
            _transcript.Children.Add(_welcome);
            FitWelcome();
            _ = LookForEnginesAsync();
        }

        /// <summary>While no model is set up: looks for agent programs on this computer and adds their buttons to the card.</summary>
        private async Task LookForEnginesAsync()
        {
            if (!NeedsSetup(_host.Settings))
                return;
            var found = await _host.FindInstalledEnginesAsync().ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => // a native host may create the view with no synchronization context of WPF: the way back to its thread is explicit
            {
                if (found.SequenceEqual(_installedEngines))
                    return;
                _installedEngines = found;
                RefreshWelcome();
            });
        }

        private void UseEngine(string id)
        {
            var settings = _host.Settings.Clone();
            settings.ActivateEngine(id);
            _host.ApplySettings(settings);
        }

        private void RemoveWelcome()
        {
            if (_welcome == null)
                return;
            _transcript.Children.Remove(_welcome);
            _welcome = null;
        }

        /// <summary>Rebuilds the empty screen after a mode or settings change while the conversation has not started.</summary>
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
        /// The empty screen: a heading, one sentence about what the agent does and a few ready questions as rows. No icon above the heading,
        /// no grid of identical cards and no badges "database, model, mode": all of that is already visible in the header and under the input box.
        /// </summary>
        private FrameworkElement BuildWelcome()
        {
            var settings = _host.Settings;
            var branding = _host.Profile.Branding;
            var root = new StackPanel { Margin = new Thickness(4, 24, 4, 56), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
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
                var setupText = new TextBlock { Text = Loc.T("Before the first question, set the provider and model: API address, key and model name."), TextWrapping = TextWrapping.Wrap, FontSize = Ui.Body }
                    .Themed(TextBlock.ForegroundProperty, "Text");
                var setupButton = new Button { Content = Loc.T("Open settings"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }.Styled("PrimaryButton");
                setupButton.Click += (s, e) => RunGuarded(() => OpenSettings("model"));
                var setup = new StackPanel(); // the button below the text: in a narrow pane a button beside it leaves the text one word per line
                setup.Children.Add(setupText);
                setup.Children.Add(setupButton);
                if (_installedEngines.Count > 0)
                {
                    setup.Children.Add(new TextBlock { Text = Loc.T("Or let a program that is already on this computer answer. It uses its own sign-in:"), TextWrapping = TextWrapping.Wrap, FontSize = Ui.Body, Margin = new Thickness(0, 14, 0, 4) }
                        .Themed(TextBlock.ForegroundProperty, "Text"));
                    var programs = new WrapPanel();
                    foreach (var engine in _installedEngines.Take(MaxEngineButtons)) // the rest are in the settings
                    {
                        var id = engine.Key;
                        var use = new Button { Content = engine.Value, Margin = new Thickness(0, 6, 8, 0) };
                        AutomationProperties.SetAutomationId(use, UiIds.UseEngine(id));
                        use.Click += (s, e) => RunGuarded(() => UseEngine(id));
                        programs.Children.Add(use);
                    }
                    setup.Children.Add(programs);
                }
                root.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RadiusPanel), Padding = new Thickness(16, 12, 14, 14), Margin = new Thickness(0, 0, 0, 20), Child = setup }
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
                Loc.F("Data the agent requests is sent to the selected model: {0}.", Destination(settings)),
                branding.WriteConfirmationNote,
            };
            var extras = settings.EngineId == EngineIds.BuiltIn ? AccessSummary(settings) : null;
            if (extras != null && extras != branding.AccessHostName)
                note.Add(Loc.F("Additional access: {0}.", extras.Replace(branding.AccessHostName + " · ", "")));
            if (!_host.ContextAllowed)
                root.Children.Add(MessageFactory.Error(string.Format(branding.ContextDisabledFormat, _host.Context.Name, settings.AllowedDatabases)));
            root.Children.Add(new TextBlock { Text = string.Join(" ", note), FontSize = Ui.Small, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 24, 0, 0) }
                .Themed(TextBlock.ForegroundProperty, "Faint"));
            return root;
        }

        /// <summary>Stretches the empty screen to the height of the visible area so that its content stands in the center instead of sticking to the top.</summary>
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

        private const int MaxEngineButtons = 5;

        private static bool NeedsSetup(ChatSettings settings) =>
            settings.EngineId == EngineIds.BuiltIn && (string.IsNullOrWhiteSpace(settings.BuiltIn.BaseUrl) || string.IsNullOrWhiteSpace(settings.ModelId));

        private static string Destination(ChatSettings settings)
        {
            if (settings.EngineId == EngineIds.BuiltIn)
                return Uri.TryCreate(settings.BuiltIn.BaseUrl, UriKind.Absolute, out var uri) ? uri.Host : Loc.T("API address not set");
            return Loc.F("via the “{0}” engine to the provider set in its settings", EngineIds.DisplayName(settings.EngineId));
        }

        // ---- IChatSink: agent events from background threads (through GatedSink) ----

        private void OnState(ChatState state, string detail) => Post(() =>
        {
            switch (state)
            {
                case ChatState.Starting:
                    SetBusy(true);
                    SetStatus(Loc.F("Starting: {0}…", detail));
                    break;
                case ChatState.Busy:
                    SetBusy(true);
                    SetStatus(Loc.T("The agent is answering… Esc to stop"));
                    break;
                case ChatState.Failed:
                    PauseGoal();
                    SetBusy(false);
                    SetStatus(Loc.T("The agent is unavailable. Fix the settings or resend the message."));
                    break;
                case ChatState.Stopped:
                    SetBusy(false);
                    break;
                default:
                    SetBusy(false);
                    SetStatus(IdleHint);
                    if (_continueGoal)
                        ContinueGoal();
                    break;
            }
        });

        private void OnAssistantText(string chunk) => Post(() =>
        {
            if (_record.Goal?.Running == true)
                _goalAnswer.Append(chunk);
            CurrentAssistant().AppendText(chunk);
            UpdateThinking();
            ScrollToEndIfAtBottom();
        });

        private void OnAssistantThought(string chunk) => Post(() => CurrentAssistant().AppendThought(chunk));

        private void OnToolActivity(string id, string title, string status) => Post(() =>
        {
            _assistant?.Complete();
            _goalAnswer.Clear();
            if (status == "declined" || status == "failed" || status == "cancelled")
                PauseGoal();
            _assistant = null; // the next answer text goes into a new block under the tool call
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
            if (_record.Goal?.Running == true)
            {
                _continueGoal = _record.Goal.Finish(stopReason, _goalAnswer.ToString());
                _recorder.Save();
                UpdateGoal();
            }
            var notice = ChatTexts.StopNotice(stopReason);
            if (notice != null)
                Add(MessageFactory.Notice(notice));
            RefreshList();
        });

        private void OnError(string message) => Post(() =>
        {
            _assistant?.Complete();
            _assistant = null;
            PauseGoal();
            Add(MessageFactory.Error(message));
            RefreshList();
        });

        private void OnNotice(string message) => Post(() => Add(MessageFactory.Notice(message)));

        /// <summary>The event sink of one connection: after the connection is reset its events no longer reach the window.</summary>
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

            private void Dispatch(Action callback)
            {
                if (Live)
                    _view.Post(() =>
                    {
                        if (Live)
                            callback();
                    });
            }

            public void StateChanged(ChatState state, string detail)
            {
                Dispatch(() => _view.OnState(state, detail));
            }

            public void AssistantText(string chunk)
            {
                Dispatch(() => _view.OnAssistantText(chunk));
            }

            public void AssistantThought(string chunk)
            {
                Dispatch(() => _view.OnAssistantThought(chunk));
            }

            public void ToolActivity(string id, string title, string status)
            {
                Dispatch(() => _view.OnToolActivity(id, title, status));
            }

            public void TurnFinished(string stopReason)
            {
                Dispatch(() => _view.OnTurnFinished(stopReason));
            }

            public void Error(string message)
            {
                Dispatch(() => _view.OnError(message));
            }

            public void Notice(string message)
            {
                Dispatch(() => _view.OnNotice(message));
            }

            public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
                Live ? _view.AskPermissionAsync(request, cancellation) : Task.FromResult<string>(null);
        }

        /// <summary>An external engine's permission question. For engines configured by us it comes only if double confirmation is on or something unusual is requested.</summary>
        private async Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>();
                if (!string.IsNullOrWhiteSpace(request.Kind))
                    lines.Add(Loc.F("Type: {0}", request.Kind));
                if (!string.IsNullOrWhiteSpace(request.RawInput))
                    lines.Add(request.RawInput.Length > 600 ? request.RawInput.Substring(0, 600) + "…" : request.RawInput);
                var buttons = request.Options.Select((o, i) => new CardButton(string.IsNullOrWhiteSpace(o.Name) ? o.OptionId : o.Name, UiIds.PermissionPrefix + i)).ToList();
                var created = new DecisionCard(Loc.F("The “{0}” engine asks for permission", request.Title ?? Loc.T("tool")), lines, buttons, "Accent");
                AddCard(created);
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, Loc.T("cancelled")))))
            {
                var index = await card.Result.ConfigureAwait(false);
                if (index < 0 || index >= request.Options.Length || !request.Options[index].IsAllow)
                    Post(PauseGoal);
                return index >= 0 && index < request.Options.Length ? request.Options[index].OptionId : null;
            }
        }

        /// <summary>The card confirming a write in the application, to disk or an extension call. Always shown, whatever agent is working: this is the security boundary.</summary>
        public async Task<ConfirmationDecision> RequestConfirmationAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var card = await _ui.InvokeAsync(() =>
            {
                _assistant = null;
                var lines = new List<string>(request.Lines ?? new string[0])
                {
                    Loc.F("Waiting for your decision until {0}.", DateTime.Now.Add(timeout).ToString("HH:mm:ss")),
                };
                var buttons = new List<CardButton> { new CardButton(string.IsNullOrWhiteSpace(request.ConfirmLabel) ? Loc.T("Confirm") : request.ConfirmLabel, UiIds.Approve) };
                if (!string.IsNullOrWhiteSpace(request.RememberLabel))
                    buttons.Add(new CardButton(request.RememberLabel, UiIds.ApproveAlways));
                buttons.Add(new CardButton(Loc.T("Decline"), UiIds.Reject));
                var created = new DecisionCard(Loc.F("The agent asks: {0}", request.Title), lines, buttons, "Warn", approveIndex: 0, subject: request.Title,
                    approveAlwaysIndex: string.IsNullOrWhiteSpace(request.RememberLabel) ? -1 : 1);
                AddCard(created);
                SetStatus(Loc.T("Waiting for your decision."));
                return created;
            }).Task.ConfigureAwait(false);

            using (cancellation.Register(() => Post(() => card.Resolve(-1, Loc.T("cancelled")))))
            {
                var finished = await Task.WhenAny(card.Result, Task.Delay(timeout)).ConfigureAwait(false);
                if (finished != card.Result)
                {
                    Post(PauseGoal);
                    Post(() => card.Resolve(-1, Loc.T("timed out")));
                    return ConfirmationDecision.TimedOut;
                }
                var index = await card.Result.ConfigureAwait(false);
                var remember = !string.IsNullOrWhiteSpace(request.RememberLabel);
                if (index == 0)
                    return ConfirmationDecision.Approved;
                if (remember && index == 1)
                    return ConfirmationDecision.ApprovedAlways;
                Post(PauseGoal);
                if (index == (remember ? 2 : 1))
                    return ConfirmationDecision.Rejected;
                return cancellation.IsCancellationRequested || Volatile.Read(ref _disposed) == 1 ? ConfirmationDecision.Cancelled : ConfirmationDecision.TimedOut;
            }
        }

        // ---- helpers ----

        private AssistantMessage CurrentAssistant()
        {
            if (_assistant == null)
            {
                _assistant = new AssistantMessage { GoalReply = _record.Goal?.Running == true };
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
                if (_openCards.Count == 0 && _status.Text == Loc.T("Waiting for your decision."))
                    SetStatus(_busy ? Loc.T("The agent is answering… Esc to stop") : IdleHint);
                UpdateThinking();
            }));
            Add(card);
            // The first card may change the viewport height during layout.
            _ui.BeginInvoke(new Action(() =>
            {
                if (!card.Result.IsCompleted)
                    _scroll.ScrollToEnd();
            }), DispatcherPriority.Background);
        }

        private void CancelOpenCards()
        {
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, Loc.T("cancelled"));
            _openCards.Clear();
        }

        private void Add(UIElement element)
        {
            var atBottom = IsAtBottom();
            HideThinking();
            _transcript.Children.Add(element);
            if (!_restoring)
                Ui.Appear(element);
            UpdateThinking();
            if (atBottom)
                _scroll.ScrollToEnd();
        }

        /// <summary>A narrow window: the captions under the input box collapse to icons, the full text stays in the tooltips.</summary>
        private void ApplyCompact()
        {
            var compact = ActualWidth - (_sidebar.Visibility == Visibility.Visible && !_sidebarOverlay ? SidebarWidth : 0) < 640;
            _accessText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _accessIcon.Margin = new Thickness(0, 0, compact ? 0 : 7, 0);
            _dbText.MaxWidth = compact ? 110 : 220;
            // A pane about 420 px wide: the wide side margins would break the row under the input box into two.
            var side = ActualWidth > 0 && ActualWidth < 520 ? 14 : 28;
            _transcript.Margin = new Thickness(side, 8, side, 20);
            _footer.Margin = new Thickness(side, 6, side, 12);
            _picker.Compact(compact);
            _modeMenu.Compact(compact);
            _effortMenu.Compact(compact);
            _engineModels.Compact(compact);
            _engineLimits.Compact(compact);
        }

        /// <summary>Blinking dots under the conversation while the agent works, there is no answer text yet and no question to the user.</summary>
        private void UpdateThinking()
        {
            HideThinking();
            var last = _transcript.Children.Cast<UIElement>().LastOrDefault();
            var answering = last is AssistantMessage message && message.Text.Length > 0;
            var asking = last is DecisionCard card && !card.Result.IsCompleted;
            if (!_busy || answering || asking)
                return;
            _thinking = new ThinkingDots();
            _transcript.Children.Add(_thinking);
        }

        /// <summary>
        /// Takes the blinking dots out of the conversation. It removes every dots element, not only the one <c>_thinking</c> points to: the field must never be
        /// cleared while the element is still in the transcript (that is how the dots stayed after an answer was interrupted by a settings change).
        /// </summary>
        private void HideThinking()
        {
            for (var i = _transcript.Children.Count - 1; i >= 0; i--)
            {
                if (_transcript.Children[i] is ThinkingDots)
                    _transcript.Children.RemoveAt(i);
            }
            _thinking = null;
        }

        private void OnTranscriptWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                return;
            var lines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3; // -1 in the Windows setting means "one page per click": take the usual 3 lines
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
            UpdateGoal();
            _send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            _stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            _picker.Chip.IsEnabled = !busy;
            if (!busy)
                _picker.Close();
            UpdateEngineControls();
            UpdateSendEnabled();
            UpdateThinking();
        }

        private void SetStatus(string text)
        {
            _statusIdle = text == IdleHint;
            _status.Text = text;
        }

        private void Post(Action action)
        {
            if (Volatile.Read(ref _disposed) == 1)
                return;
            if (_ui.CheckAccess())
                RunGuarded(action);
            else
                _ui.BeginInvoke(new Action(() => RunGuarded(action)));
        }

        /// <summary>An exception in a chat event handler must not go into the host's Dispatcher: it could close the tab or crash the host. Write it to the log.</summary>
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

        // ---- for interface snapshots (UiPreview) ----

        /// <summary>Shows as if the agent is working: the Stop button and the blinking dots.</summary>
        internal void PreviewBusy() => SetBusy(true);

        /// <summary>The content of the model picker window for a snapshot.</summary>
        internal FrameworkElement PreviewModelPicker() => _picker.TakePanelForPreview();

        /// <summary>The access mode list for a snapshot.</summary>
        internal FrameworkElement PreviewModeMenu() => _modeMenu.TakePanelForPreview();

        /// <summary>The reasoning effort list for a snapshot.</summary>
        internal FrameworkElement PreviewEffortMenu() => _effortMenu.TakePanelForPreview();

        internal void PreviewAdd(UIElement element) => Add(element);

        /// <summary>For snapshots and checks: "docked" the list on the left, "overlay" over the conversation, "hidden" hidden.</summary>
        internal string PreviewSidebarMode() => _sidebar.Visibility != Visibility.Visible ? "hidden" : _sidebarOverlay ? "overlay" : "docked";

        internal void PreviewOpenSettings(string tab) => OpenSettings(tab);

        internal SettingsWindow PreviewSettingsWindow => _settingsWindow;

        /// <summary>Whether the empty screen fits into the visible width of the conversation (it used to have a fixed width and got clipped).</summary>
        internal bool PreviewWelcomeFits() => _welcome == null || _welcome.ActualWidth <= _scroll.ViewportWidth - _transcript.Margin.Left - _transcript.Margin.Right + 0.5;

        /// <summary>Puts the keyboard focus on the mode button; returns whether it worked (the window must be active).</summary>
        internal bool PreviewFocusModeChip()
        {
            _modeMenu.Chip.Focus();
            return _modeMenu.Chip.IsKeyboardFocused;
        }

        internal void PreviewSetInput(string text) => _input.Text = text;

        internal string PreviewInput => _input.Text;

        internal int PreviewTranscriptCount => _transcript.Children.Count;

        /// <summary>How many blinking-dots elements are in the conversation (must be 0 when the agent is not working).</summary>
        internal int PreviewThinkingCount => _transcript.Children.OfType<ThinkingDots>().Count();

        /// <summary>The chat thinks the agent is working (the Stop button is shown).</summary>
        internal bool PreviewIsBusy => _busy;

        /// <summary>Redraws the chat list so that the open chat is selected in it (in a live window the user's choice does this itself).</summary>
        internal void PreviewRefreshList() => RefreshList();

        /// <summary>Scrolls the conversation to the start (for a snapshot of a whole answer).</summary>
        internal void PreviewScrollTop() => _scroll.ScrollToHome();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            _host.SettingsChanged -= OnSettingsChanged;
            _host.Mode.Changed -= OnModeChangedElsewhere;
            _host.EffortChanged -= OnEffortChangedElsewhere;
            _host.EngineReleasing -= OnEngineReleasing;
            _host.AccessChanged -= OnAccessChangedElsewhere;
            ChatTheme.Changed -= OnThemeChanged;
            _settingsWindow?.Close();
            var session = _session;
            _session = null;
            session?.Dispose();
            foreach (var card in _openCards.ToArray())
                card.Resolve(-1, Loc.T("cancelled"));
        }
    }
}
