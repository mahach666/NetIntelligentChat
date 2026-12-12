using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Accounts
{
    /// <summary>A sign-in could not be completed. The message is meant for the user.</summary>
    public sealed class SignInException : Exception
    {
        public SignInException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>The API key a sign-in produced.</summary>
    public sealed class SignInKey
    {
        public string ApiKey { get; set; }

        /// <summary>Provider-side user id when the provider returns one (display only).</summary>
        public string UserId { get; set; }
    }

    /// <summary>
    /// "Sign in with OpenRouter": the OAuth PKCE flow OpenRouter documents for apps (https://openrouter.ai/docs/guides/overview/auth/oauth).
    /// The browser opens openrouter.ai, the user approves, OpenRouter redirects to a loopback address of this computer with a one-time code,
    /// and the code is exchanged for an API key that belongs to the user's own OpenRouter account. The key is then used like any pasted key.
    /// The chat never sees the user's OpenRouter password.
    /// </summary>
    public static class OpenRouterSignIn
    {
        public const string AuthorizeUrl = "https://openrouter.ai/auth";
        public const string ExchangeUrl = "https://openrouter.ai/api/v1/auth/keys";
        public const string Host = "openrouter.ai";

        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

        /// <summary>true when an API address belongs to OpenRouter (the settings window offers the sign-in button for it).</summary>
        public static bool IsOpenRouterAddress(string baseUrl)
        {
            if (!Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri))
                return false;
            return uri.Host.Equals(Host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The address the browser is sent to (exposed for tests and for showing a link when the browser could not be opened).</summary>
        public static string BuildAuthorizeUrl(string callbackUrl, Pkce pkce, string keyLabel)
        {
            var url = new StringBuilder(AuthorizeUrl)
                .Append("?callback_url=").Append(Uri.EscapeDataString(callbackUrl))
                .Append("&code_challenge=").Append(Uri.EscapeDataString(pkce.Challenge))
                .Append("&code_challenge_method=S256")
                .Append("&state=").Append(Uri.EscapeDataString(pkce.State));
            if (!string.IsNullOrWhiteSpace(keyLabel))
                url.Append("&key_label=").Append(Uri.EscapeDataString(keyLabel.Trim()));
            return url.ToString();
        }

        /// <summary>
        /// Runs the whole sign-in.
        /// </summary>
        /// <param name="http">Client for the code exchange.</param>
        /// <param name="openBrowser">Opens the address in the user's browser; returns false when it could not.</param>
        /// <param name="keyLabel">Name of the key in the user's OpenRouter dashboard (the host application's name).</param>
        /// <param name="pageTitle">Application name for the page the browser ends on.</param>
        /// <param name="onAuthorizeUrl">Gets the address as soon as it is built, so the window can show it as a link to copy.</param>
        public static async Task<SignInKey> RunAsync(
            HttpClient http,
            Func<string, bool> openBrowser,
            string keyLabel,
            string pageTitle,
            TimeSpan timeout,
            CancellationToken cancellation,
            Action<string> onAuthorizeUrl = null)
        {
            var pkce = Pkce.Create();
            using (var receiver = new LoopbackReceiver("/callback", pageTitle))
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                var url = BuildAuthorizeUrl(receiver.RedirectUri, pkce, keyLabel);
                onAuthorizeUrl?.Invoke(url);
                if (!openBrowser(url))
                    throw new SignInException(Loc.T("The browser could not be opened. Copy the sign-in link from the window into a browser."));

                IDictionary<string, string> query;
                try
                {
                    query = await receiver.WaitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new SignInException(Loc.T("Signing in with OpenRouter was not completed in time. Try again."));
                }

                if (query.TryGetValue("error", out var error))
                    throw new SignInException(Loc.F("OpenRouter did not grant access ({0}).", Clip(error)));
                // The PKCE verifier already ties the code to this attempt; a state that is present must match as well.
                if (query.TryGetValue("state", out var state) && !string.Equals(state, pkce.State, StringComparison.Ordinal))
                    throw new SignInException(Loc.T("The sign-in answer did not belong to this attempt and was ignored. Try again."));
                if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
                    throw new SignInException(Loc.T("OpenRouter sent no sign-in code. Try again."));

                return await ExchangeAsync(http, code, pkce, limit.Token).ConfigureAwait(false);
            }
        }

        /// <summary>Exchanges the one-time code for the user's API key.</summary>
        public static async Task<SignInKey> ExchangeAsync(HttpClient http, string code, Pkce pkce, CancellationToken cancellation)
        {
            var body = new JObject
            {
                ["code"] = code,
                ["code_verifier"] = pkce.Verifier,
                ["code_challenge_method"] = "S256",
            };
            using (var request = new HttpRequestMessage(HttpMethod.Post, ExchangeUrl))
            {
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                HttpResponseMessage response;
                try
                {
                    response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    throw new SignInException(Loc.F("Could not reach OpenRouter: {0}", ex.Message), ex);
                }

                using (response)
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new SignInException(Loc.F("OpenRouter refused the sign-in code (HTTP {0}). Try again.", (int)response.StatusCode));

                    JObject json;
                    try
                    {
                        json = JObject.Parse(text);
                    }
                    catch (JsonException ex)
                    {
                        throw new SignInException(Loc.T("OpenRouter answered with something that is not a key. Try again."), ex);
                    }
                    var key = (string)json["key"];
                    if (string.IsNullOrWhiteSpace(key))
                        throw new SignInException(Loc.T("OpenRouter answered without a key. Try again."));
                    return new SignInKey { ApiKey = key.Trim(), UserId = (string)json["user_id"] };
                }
            }
        }

        private static string Clip(string text) => text == null ? "" : text.Length > 60 ? text.Substring(0, 60) + "…" : text;
    }
}
