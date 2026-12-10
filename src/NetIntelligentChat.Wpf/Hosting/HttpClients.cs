using System;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace NetIntelligentChat.Wpf.Hosting
{
    internal static class HttpClients
    {
        /// <summary>
        /// HttpClient для запросов к модели. Прокси берётся из системных настроек Windows и использует учётные данные пользователя
        /// (корпоративные NTLM/Kerberos-прокси), без изменения прокси по умолчанию в процессе клиента.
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
            // Ожидание ответа ограничивает сам клиент (между фрагментами потока), а не общий таймаут HttpClient: ответы бывают долгими.
            return new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
        }

        /// <summary>В процессах, собранных под старые версии .NET Framework, TLS 1.2 по умолчанию выключен. Включаем его добавлением, ничего не отключая.</summary>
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
