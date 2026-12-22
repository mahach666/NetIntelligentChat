using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    public sealed partial class SettingsWindow
    {
        private TabItem _updatesTab;
        private readonly CheckBox _autoUpdates = new CheckBox();

        private void AddUpdatesTab()
        {
            var updates = _host.Updates;
            var page = new StackPanel();
            page.Children.Add(Heading(_host.Profile.ProductId + " " + _host.Profile.Version, first: true));
            _autoUpdates.Content = Wrapped(Loc.T("Check for updates when the chat opens"));
            AutomationProperties.SetName(_autoUpdates, Loc.T("Check for updates when the chat opens"));
            _autoUpdates.Margin = new Thickness(0, 10, 0, 0);
            _autoUpdates.IsChecked = _settings.CheckHostUpdates;
            page.Children.Add(_autoUpdates);
            var status = Hint("");
            page.Children.Add(status);
            var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            var check = new Button { Content = Loc.T("Check for updates") };
            var install = new Button { Content = Loc.T("Install update…"), Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetAutomationId(check, "CheckHostUpdates");
            AutomationProperties.SetAutomationId(install, "InstallHostUpdate");
            actions.Children.Add(check);
            actions.Children.Add(install);
            page.Children.Add(actions);
            _updatesTab = new TabItem { Header = Loc.T("Updates"), Content = Page(page) };
            _tabs.Items.Add(_updatesTab);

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
                    !ConfirmDialog.Ask(this, Loc.T("Updates"), offer.Confirmation, Loc.T("Install"), safeDefault: true))) return;
                check.IsEnabled = install.IsEnabled = false;
                status.Text = applying ? Loc.T("Installing…") : Loc.T("Checking…");
                try
                {
                    if (applying) await updates.InstallAsync(offer);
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
