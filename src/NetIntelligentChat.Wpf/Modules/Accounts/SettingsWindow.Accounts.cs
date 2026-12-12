using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NetIntelligentChat.Core.Accounts;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Wpf.Modules;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Settings window part of the Accounts module: "Sign in with OpenRouter" under the API key. The button appears while the provider's address
    /// is an OpenRouter address. The browser does the sign-in; the window only receives the API key that OpenRouter creates for the user.
    /// </summary>
    internal sealed partial class SettingsWindow
    {
        private readonly StackPanel _signInPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _signInButton = new Button { Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _signInStatus = Note();
        private readonly TextBox _signInLink = new TextBox { IsReadOnly = true, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0), FontFamily = UiKit.Mono };
        private CancellationTokenSource _signIn;

        private bool AccountsEnabled => _host.HasModule(ModuleIds.Accounts);

        partial void AddAccountSignIn(StackPanel page)
        {
            if (!AccountsEnabled)
                return;
            _signInButton.Content = Loc.T("Sign in with OpenRouter");
            AutomationProperties.SetAutomationId(_signInButton, UiIds.SettingsSignIn);
            AutomationProperties.SetAutomationId(_signInLink, UiIds.SettingsSignInLink);
            _signInButton.Click += async (s, e) => await SignInWithOpenRouterAsync();
            _baseUrl.TextChanged += (s, e) => UpdateAccountSignIn();
            _signInPanel.Children.Add(_signInButton);
            _signInPanel.Children.Add(Hint(Loc.T("No key yet? Sign in to your OpenRouter account in the browser: the key is created for you and filled in above. The chat never sees your password.")));
            _signInPanel.Children.Add(_signInStatus);
            _signInPanel.Children.Add(_signInLink);
            page.Children.Add(_signInPanel);
            Closed += (s, e) => _signIn?.Cancel();
        }

        partial void UpdateAccountSignIn()
        {
            if (!AccountsEnabled)
                return;
            _signInPanel.Visibility = OpenRouterSignIn.IsOpenRouterAddress(_baseUrl.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetSignInStatus(string text, string brush)
        {
            _signInStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
            _signInStatus.Text = text;
        }

        private async Task SignInWithOpenRouterAsync()
        {
            if (_signIn != null)
            {
                _signIn.Cancel(); // the same button cancels a sign-in that is waiting for the browser
                return;
            }

            var cancellation = _signIn = new CancellationTokenSource();
            _signInButton.Content = Loc.T("Cancel sign-in");
            _signInLink.Visibility = Visibility.Collapsed;
            SetSignInStatus(Loc.T("Waiting for you in the browser: approve the access on the OpenRouter page, then come back here."), "Muted");
            try
            {
                SignInKey key;
                using (var http = _host.CreateHttpClient())
                {
                    key = await OpenRouterSignIn.RunAsync(
                        http, BrowserLauncher.Open, _host.Profile.AppName, _host.Profile.AppName, OpenRouterSignIn.DefaultTimeout, cancellation.Token,
                        url =>
                        {
                            _signInLink.Text = url;
                            _signInLink.Visibility = Visibility.Visible;
                        }).ConfigureAwait(true);
                }

                _host.Redactor.Add(key.ApiKey);
                _apiKey.Password = key.ApiKey;
                _clearKey.IsChecked = false;
                _signInLink.Visibility = Visibility.Collapsed;
                SetSignInStatus(Loc.T("Signed in. The key is filled in above: press Save to keep it."), "Success");
            }
            catch (SignInException ex)
            {
                SetSignInStatus(ex.Message, "Danger");
            }
            catch (OperationCanceledException)
            {
                _signInLink.Visibility = Visibility.Collapsed;
                SetSignInStatus(Loc.T("Sign-in cancelled."), "Muted");
            }
            finally
            {
                _signIn = null;
                _signInButton.Content = Loc.T("Sign in with OpenRouter");
            }
        }
    }
}
