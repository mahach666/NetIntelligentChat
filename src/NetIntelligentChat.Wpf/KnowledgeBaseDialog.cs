using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Connects a knowledge base (a server such as EzRag): the address and the access key, a check that tells at once whether both work.
    /// The result is an ordinary MCP server entry for the Extensions tab, so everything else (tool names, confirmations, removal) is the same.
    /// </summary>
    internal sealed class KnowledgeBaseDialog : ThemedDialog
    {
        private readonly TextBox _address = new TextBox { MinWidth = 420 };
        private readonly PasswordBox _key = new PasswordBox { MinWidth = 420 };
        private readonly TextBlock _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, MinHeight = 34, Margin = new Thickness(0, 12, 0, 0) };
        private readonly Button _check;
        private readonly Func<HttpClient> _http;
        private readonly IReadOnlyCollection<string> _usedNames;
        private CancellationTokenSource _running;

        private KnowledgeBaseDialog(Window owner, Func<HttpClient> http, IEnumerable<string> usedNames) : base(owner, Loc.T("Add a knowledge base"))
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _usedNames = (usedNames ?? Enumerable.Empty<string>()).ToList();

            AutomationProperties.SetAutomationId(_address, UiIds.KnowledgeBaseAddress);
            AutomationProperties.SetAutomationId(_key, UiIds.KnowledgeBaseKey);
            AutomationProperties.SetAutomationId(_result, UiIds.KnowledgeBaseResult);

            var intro = new TextBlock
            {
                Text = Loc.T("A knowledge base keeps your documents and lets the agent search them and read their pages and pictures. EzRag is one: open its page, go to the Connect tab and copy the address and the access key here."),
                TextWrapping = TextWrapping.Wrap,
                FontSize = Ui.Small,
                LineHeight = 17,
            }.Themed(TextBlock.ForegroundProperty, "Muted");

            _check = DialogButton(Loc.T("Check"), false);
            AutomationProperties.SetAutomationId(_check, UiIds.KnowledgeBaseCheck);
            _check.Margin = new Thickness(0);
            _check.Click += async (s, e) => await CheckAsync();
            var add = DialogButton(Loc.T("Add"), true, isDefault: true);
            AutomationProperties.SetAutomationId(add, UiIds.KnowledgeBaseAdd);
            add.Click += (s, e) => Accept();
            var cancel = DialogButton(Loc.T("Cancel"), false, isCancel: true);

            var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
            DockPanel.SetDock(_check, Dock.Left);
            buttons.Children.Add(_check);
            DockPanel.SetDock(add, Dock.Right);
            buttons.Children.Add(add);
            DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(cancel);

            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20), MinWidth = 440, MaxWidth = 480 };
            root.Children.Add(intro);
            root.Children.Add(Labeled(Loc.T("Server address, for example http://localhost:8765"), _address));
            root.Children.Add(Labeled(Loc.T("Access key"), _key));
            root.Children.Add(_result);
            root.Children.Add(buttons);
            Content = root;

            Loaded += (s, e) => _address.Focus();
            Closed += (s, e) => _running?.Cancel();
        }

        /// <summary>Returns the new server entry, or null if the user cancelled.</summary>
        public static McpServerSetting Ask(Window owner, Func<HttpClient> http, IEnumerable<string> usedNames)
        {
            var dialog = new KnowledgeBaseDialog(owner, http, usedNames);
            return dialog.ShowDialog() == true ? dialog.Result : null;
        }

        public McpServerSetting Result { get; private set; }

        /// <summary>For the interface snapshots: the window with the fields filled in, not shown as a dialog.</summary>
        internal static KnowledgeBaseDialog ForPreview(Window owner, Func<HttpClient> http, string address, string key)
        {
            var dialog = new KnowledgeBaseDialog(owner, http, null);
            dialog._address.Text = address ?? "";
            dialog._key.Password = key ?? "";
            return dialog;
        }

        /// <summary>For the interface snapshots: shows the outcome of a check in the window like the Check button does.</summary>
        internal void PreviewShow(ConnectionCheck check) => Show(check.Message, check.Ok ? "Success" : "Danger");

        private static UIElement Labeled(string label, UIElement control)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var caption = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, "Text");
            panel.Children.Add(caption);
            panel.Children.Add(control);
            AutomationProperties.SetLabeledBy(control, caption);
            return panel;
        }

        private void Show(string text, string brush)
        {
            _result.SetResourceReference(TextBlock.ForegroundProperty, brush);
            _result.Text = text;
        }

        /// <summary>The entry the typed address and key describe, or false with the reason shown in the window.</summary>
        private bool TryBuild(out McpServerSetting server)
        {
            server = null;
            if (!KnowledgeBaseSetup.TryNormalizeAddress(_address.Text, out var address, out var keyFromAddress, out var problem))
            {
                Show(problem, "Danger");
                _address.Focus();
                return false;
            }
            var key = _key.Password.Length > 0 ? _key.Password : keyFromAddress;
            server = KnowledgeBaseSetup.Create(address, key, _usedNames);
            return true;
        }

        private async Task CheckAsync()
        {
            if (!TryBuild(out var server))
                return;
            _running?.Cancel();
            var cancellation = _running = new CancellationTokenSource();
            _check.IsEnabled = false;
            Show(Loc.T("Checking…"), "Muted");
            try
            {
                ConnectionCheck check;
                using (var http = _http())
                    check = await KnowledgeBaseSetup.CheckAsync(http, server, cancellation.Token);
                if (!cancellation.IsCancellationRequested)
                    Show(check.Message, check.Ok ? "Success" : "Danger");
            }
            catch (OperationCanceledException)
            {
                // The window was closed during the check.
            }
            finally
            {
                _check.IsEnabled = true;
            }
        }

        private void Accept()
        {
            if (!TryBuild(out var server))
                return;
            Result = server;
            DialogResult = true;
        }
    }
}
