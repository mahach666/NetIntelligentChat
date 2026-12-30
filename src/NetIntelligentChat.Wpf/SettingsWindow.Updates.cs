using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Wpf
{
    public sealed partial class SettingsWindow
    {
        private TabItem _updatesTab;
        private readonly CheckBox _autoUpdates = new CheckBox();

        private void AddUpdatesTab()
        {
            var page = new StackPanel();
            _autoUpdates.Content = Wrapped(Loc.T("Check for updates when the chat opens"));
            AutomationProperties.SetName(_autoUpdates, Loc.T("Check for updates when the chat opens"));
            _autoUpdates.Margin = new Thickness(0, 4, 0, 0);
            _autoUpdates.IsChecked = _settings.CheckHostUpdates;
            page.Children.Add(_autoUpdates);
            if (_host.Updates != null)
                AddUpdates(page, _host.Profile.ProductId + " " + _host.Profile.Version, _host.Updates, "HostUpdate", "", () => System.Threading.Tasks.Task.CompletedTask);
            if (_host.EngineUpdates != null)
                AddUpdates(page, EngineIds.DisplayName(_host.Settings.EngineId), _host.EngineUpdates, "EngineUpdate",
                    Loc.T("If the engine is running in the chat, it is ended first: an unfinished answer is cut off. The next message starts it again with the text of the chat, but without the earlier results of its tools.") + "\n\n", _host.ReleaseEngineAsync);
            _updatesTab = new TabItem { Header = Loc.T("Updates"), Content = Page(page) };
            _tabs.Items.Add(_updatesTab);
        }

        /// <summary>One thing that can be updated: its name, the state, the buttons.</summary>
        /// <param name="warning">What <paramref name="release"/> costs the user, before the text of the confirmation.</param>
        /// <param name="release">Ends what would keep the files of the old version in use.</param>
        private void AddUpdates(StackPanel page, string title, ChatUpdateSession updates, string id, string warning, Func<System.Threading.Tasks.Task> release)
        {
            page.Children.Add(Heading(title));
            var status = Hint("");
            page.Children.Add(status);
            var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            var check = new Button { Content = Loc.T("Check for updates") };
            var install = new Button { Content = Loc.T("Install update…"), Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetAutomationId(check, "Check" + id + "s");
            AutomationProperties.SetAutomationId(install, "Install" + id);
            actions.Children.Add(check);
            actions.Children.Add(install);
            page.Children.Add(actions);

            void Refresh(string error = null)
            {
                check.IsEnabled = !updates.Busy;
                install.Visibility = !updates.Busy && updates.Current?.InstallAsync != null ? Visibility.Visible : Visibility.Collapsed;
                status.SetResourceReference(TextBlock.ForegroundProperty, error == null ? "Muted" : "Danger");
                status.Text = error ?? (updates.Busy ? Loc.T("Checking…") : updates.Current?.Message ?? "");
            }

            async void Run(object sender, RoutedEventArgs args)
            {
                if (updates.Busy) return;
                var offer = updates.Current;
                bool applying = sender == install;
                if (applying && (offer?.InstallAsync == null ||
                    !ConfirmDialog.Ask(this, Loc.T("Updates"), warning + offer.Confirmation, Loc.T("Install"), safeDefault: true))) return;
                check.IsEnabled = install.IsEnabled = false;
                status.Text = applying ? Loc.T("Installing…") : Loc.T("Checking…");
                try
                {
                    if (applying)
                    {
                        await release();
                        await updates.InstallAsync(offer);
                    }
                    else await updates.CheckAsync(true);
                    Refresh();
                }
                catch (Exception ex) { Refresh(ex.Message); }
                finally { install.IsEnabled = true; }
            }

            void Changed() => Refresh();
            updates.Changed += Changed;
            Closed += (s, e) => updates.Changed -= Changed;
            check.Click += Run;
            install.Click += Run;
            Refresh();
        }
    }
}
