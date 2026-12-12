using System;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace NetIntelligentChat.Wpf.Hosting
{
    internal static class HttpClients
    {
        /// <summary>
        /// An HttpClient for requests to the model. The proxy is taken from the Windows system settings and uses the user's credentials
        /// (corporate NTLM/Kerberos proxies), without changing the default proxy in the host process.
        /// </summary>
        public static HttpClient Create(Action<string, object> log, bool followRedirects = true)
        {
            EnsureTls12(log);
            var handler = new HttpClientHandler
            {
                UseProxy = true,
                AllowAutoRedirect = followRedirects,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            try
            {
                var proxy = WebRequest.GetSystemWebProxy();
                proxy.Credentials = CredentialCache.DefaultCredentials;
                handler.Proxy = proxy;
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException)
            {
                log?.Invoke("proxy-default", ex.Message);
            }
            // The answer wait is limited by the client itself (between stream fragments), not by the HttpClient's overall timeout: answers can be long.
            return new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
        }

        /// <summary>In processes built for old versions of .NET Framework TLS 1.2 is off by default. Turn it on by adding it, disabling nothing.</summary>
        private static void EnsureTls12(Action<string, object> log)
        {
            try
            {
                if ((ServicePointManager.SecurityProtocol & SecurityProtocolType.Tls12) == 0)
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    log?.Invoke("tls12-enabled", null);
                }
            }
            catch (NotSupportedException ex)
            {
                log?.Invoke("tls12-failed", ex.Message);
            }
        }
    }
}
