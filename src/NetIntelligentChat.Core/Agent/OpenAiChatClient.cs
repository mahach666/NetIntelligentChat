using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Agent
{
    public sealed class ModelToolCall
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Arguments { get; set; }
    }

    /// <summary>Ответ модели на один запрос chat/completions, собранный из потока или целого ответа.</summary>
    public sealed class ModelResponse
    {
        public string Content { get; set; } = "";

        /// <summary>Рассуждения (поле reasoning_content или reasoning). Некоторые провайдеры требуют вернуть их в следующем запросе вместе с вызовами инструментов.</summary>
        public string Reasoning { get; set; } = "";

        public List<ModelToolCall> ToolCalls { get; } = new List<ModelToolCall>();
        public string FinishReason { get; set; }

        /// <summary>Расход токенов, если провайдер его прислал (поле usage). Нужен только для журнала.</summary>
        public int? PromptTokens { get; set; }
        public int? CompletionTokens { get; set; }
    }

    /// <summary>
    /// Клиент OpenAI-совместимого API chat/completions: потоковый ответ (SSE) с разбором вызовов инструментов; если сервер
    /// потоком не отвечает, читает обычный JSON. Ключ уходит только в заголовок Authorization, в тексты ошибок и журнал не попадает.
    /// </summary>
    public sealed class OpenAiChatClient
    {
        private const int ErrorBodyLimit = 600;

        private readonly HttpClient _http;
        private readonly BuiltInAgentSettings _settings;
        private readonly string _sessionId = "ses_" + Guid.NewGuid().ToString("N");

        public OpenAiChatClient(HttpClient http, BuiltInAgentSettings settings)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public static Uri EndpointOf(string baseUrl)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            if (trimmed.Length == 0)
                throw new AgentException(Loc.T("Не задан адрес API модели. Откройте настройки чата и укажите адрес, например https://api.openai.com/v1."));
            if (!trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                trimmed += "/chat/completions";
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new AgentException(Loc.F("Адрес API модели некорректен: {0}", baseUrl));
            return uri;
        }

        /// <summary>Адрес списка моделей: рядом с chat/completions, то есть {база}/models.</summary>
        public static Uri ModelsEndpointOf(string baseUrl)
        {
            var chat = EndpointOf(baseUrl).ToString();
            return new Uri(chat.Substring(0, chat.Length - "/chat/completions".Length) + "/models");
        }

        private void ApplyAuthentication(HttpRequestMessage request)
        {
            if (!string.IsNullOrEmpty(_settings.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
            foreach (var header in _settings.Headers ?? new List<EnvVarSetting>())
            {
                if (!string.IsNullOrWhiteSpace(header?.Name) && header.Value != null)
                    request.Headers.TryAddWithoutValidation(header.Name.Trim(), header.Value);
            }
            // Часть провайдеров (OpenCode) без идентификатора беседы отвечает 400: он один на всё время работы клиента, то есть на одну беседу.
            // Свой заголовок с тем же именем из настроек важнее.
            var sessionHeader = ProviderPreset.SessionHeaderFor(_settings.BaseUrl);
            if (sessionHeader != null && !request.Headers.Contains(sessionHeader))
                request.Headers.TryAddWithoutValidation(sessionHeader, _sessionId);
        }

        /// <summary>
        /// Список моделей провайдера (GET {база}/models). Не у всех провайдеров он есть: тогда бросает <see cref="AgentException"/>,
        /// а пользователь вводит имя модели вручную. Понимает ответ OpenAI ({"data":[{"id":..}]}), массив и Ollama ({"models":[{"name":..}]}).
        /// </summary>
        public async Task<List<string>> ListModelsAsync(CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, ModelsEndpointOf(_settings.BaseUrl));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            ApplyAuthentication(request);

            var timeout = TimeSpan.FromSeconds(Math.Max(5, Math.Min(_settings.TimeoutSeconds, 60)));
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new AgentException(Loc.F("Провайдер не ответил за {0} с. Проверьте адрес, сеть и прокси.", (int)timeout.TotalSeconds));
                }
                catch (HttpRequestException ex)
                {
                    throw new AgentException(Loc.F("Не удалось подключиться к API модели: {0} Проверьте адрес, сеть и прокси.", Describe(ex)), false, ex);
                }

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        var error = await ErrorOfAsync(response).ConfigureAwait(false);
                        throw new AgentException(Loc.F("Список моделей получить не удалось. {0}", error.Message));
                    }
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    try
                    {
                        return ModelCatalog.OnlyChatModels(ParseModels(JToken.Parse(text)));
                    }
                    catch (JsonException)
                    {
                        throw new AgentException(Loc.T("Провайдер вернул список моделей в неизвестном формате. Введите имя модели вручную."));
                    }
                }
            }
        }

        public static List<string> ParseModels(JToken json)
        {
            JArray items = json as JArray ?? (json as JObject)?["data"] as JArray ?? (json as JObject)?["models"] as JArray;
            if (items == null)
                return new List<string>();
            return items
                .Select(i => i.Type == JTokenType.String ? (string)i : (string)i["id"] ?? (string)i["name"] ?? (string)i["model"])
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <param name="effort">Усилие рассуждения (поле запроса по провайдеру); null: не отправлять.</param>
        public async Task<ModelResponse> CompleteAsync(string model, IReadOnlyList<JObject> messages, IReadOnlyList<JObject> tools,
            Action<string> onText, Action<string> onReasoning, CancellationToken cancellation, EffortRequest effort = null)
        {
            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = new JArray(messages),
                ["stream"] = true,
            };
            if (tools.Count > 0)
                body["tools"] = new JArray(tools);
            if (_settings.Temperature.HasValue)
                body["temperature"] = _settings.Temperature.Value;
            effort?.ApplyTo(body);

            var request = new HttpRequestMessage(HttpMethod.Post, EndpointOf(_settings.BaseUrl))
            {
                Content = new StringContent(body.ToString(Formatting.None), new UTF8Encoding(false), "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.ExpectContinue = false; // .NET Framework иначе шлёт Expect: 100-continue: лишний круг связи, а часть прокси отвечает 502
            ApplyAuthentication(request);

            var timeout = TimeSpan.FromSeconds(Math.Max(5, _settings.TimeoutSeconds));
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                idle.CancelAfter(timeout);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new AgentException(Loc.F("Модель не ответила за {0} с. Проверьте адрес API, сеть и прокси.", (int)timeout.TotalSeconds));
                }
                catch (HttpRequestException ex)
                {
                    throw new AgentException(Loc.F("Не удалось подключиться к API модели: {0} Проверьте адрес, сеть и прокси.", Describe(ex)), false, ex);
                }

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                        throw await ErrorOfAsync(response).ConfigureAwait(false);

                    var isStream = response.Content.Headers.ContentType?.MediaType?.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0;
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (idle.Token.Register(() => stream.Dispose()))
                    {
                        try
                        {
                            return isStream
                                ? await ReadStreamAsync(stream, onText, onReasoning, idle, timeout).ConfigureAwait(false)
                                : await ReadWholeAsync(stream, onText, onReasoning).ConfigureAwait(false);
                        }
                        catch (Exception ex) when ((ex is ObjectDisposedException || ex is IOException || ex is OperationCanceledException) && idle.IsCancellationRequested)
                        {
                            if (cancellation.IsCancellationRequested)
                                throw new OperationCanceledException(cancellation);
                            throw new AgentException(Loc.F("Модель перестала отвечать: нет данных {0} с.", (int)timeout.TotalSeconds));
                        }
                    }
                }
            }
        }

        private static async Task<ModelResponse> ReadStreamAsync(Stream stream, Action<string> onText, Action<string> onReasoning,
            CancellationTokenSource idle, TimeSpan timeout)
        {
            var result = new ModelResponse();
            var content = new StringBuilder();
            var reasoning = new StringBuilder();
            var calls = new SortedDictionary<int, ModelToolCall>();
            var arguments = new Dictionary<int, StringBuilder>();

            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            {
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    idle.CancelAfter(timeout);
                    if (line.Length == 0 || line[0] == ':' || !line.StartsWith("data:", StringComparison.Ordinal))
                        continue;
                    var data = line.Substring(5).Trim();
                    if (data == "[DONE]")
                        break;

                    JObject chunk;
                    try
                    {
                        chunk = JObject.Parse(data);
                    }
                    catch (JsonException)
                    {
                        continue; // служебная строка провайдера
                    }

                    var error = chunk["error"];
                    if (error != null && error.Type != JTokenType.Null)
                        throw new AgentException(Loc.F("Модель вернула ошибку: {0}", (string)error["message"] ?? error.ToString(Formatting.None)));

                    ReadUsage(chunk, result);
                    var choice = chunk["choices"]?.FirstOrDefault();
                    if (choice == null)
                        continue;
                    var finish = (string)choice["finish_reason"];
                    if (!string.IsNullOrEmpty(finish))
                        result.FinishReason = finish;

                    var delta = choice["delta"];
                    if (delta == null)
                        continue;

                    var text = (string)delta["content"];
                    if (!string.IsNullOrEmpty(text))
                    {
                        content.Append(text);
                        onText?.Invoke(text);
                    }
                    var thought = (string)(delta["reasoning_content"] ?? delta["reasoning"]);
                    if (!string.IsNullOrEmpty(thought))
                    {
                        reasoning.Append(thought);
                        onReasoning?.Invoke(thought);
                    }

                    if (delta["tool_calls"] is JArray deltaCalls)
                    {
                        foreach (var part in deltaCalls)
                        {
                            var index = (int?)part["index"] ?? 0;
                            if (!calls.TryGetValue(index, out var call))
                            {
                                call = new ModelToolCall();
                                calls[index] = call;
                                arguments[index] = new StringBuilder();
                            }
                            var id = (string)part["id"];
                            if (!string.IsNullOrEmpty(id))
                                call.Id = id;
                            var name = (string)part["function"]?["name"];
                            if (!string.IsNullOrEmpty(name))
                                call.Name = (call.Name ?? "") + name;
                            var piece = (string)part["function"]?["arguments"];
                            if (!string.IsNullOrEmpty(piece))
                                arguments[index].Append(piece);
                        }
                    }
                }
            }

            result.Content = content.ToString();
            result.Reasoning = reasoning.ToString();
            foreach (var pair in calls)
            {
                pair.Value.Arguments = arguments[pair.Key].ToString();
                result.ToolCalls.Add(pair.Value);
            }
            return result;
        }

        private static void ReadUsage(JObject json, ModelResponse result)
        {
            if (!(json["usage"] is JObject usage))
                return;
            result.PromptTokens = (int?)usage["prompt_tokens"] ?? result.PromptTokens;
            result.CompletionTokens = (int?)usage["completion_tokens"] ?? result.CompletionTokens;
        }

        private static async Task<ModelResponse> ReadWholeAsync(Stream stream, Action<string> onText, Action<string> onReasoning)
        {
            string text;
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
                text = await reader.ReadToEndAsync().ConfigureAwait(false);

            JObject json;
            try
            {
                json = JObject.Parse(text);
            }
            catch (JsonException)
            {
                throw new AgentException(Loc.F("Модель вернула не JSON: {0}", Truncate(text, ErrorBodyLimit)));
            }

            var error = json["error"];
            if (error != null && error.Type != JTokenType.Null)
                throw new AgentException(Loc.F("Модель вернула ошибку: {0}", (string)error["message"] ?? error.ToString(Formatting.None)));

            var choice = json["choices"]?.FirstOrDefault();
            var message = choice?["message"];
            var result = new ModelResponse { FinishReason = (string)choice?["finish_reason"] };
            ReadUsage(json, result);
            if (message == null)
                throw new AgentException(Loc.F("В ответе модели нет сообщения: {0}", Truncate(text, ErrorBodyLimit)));

            result.Content = (string)message["content"] ?? "";
            result.Reasoning = (string)(message["reasoning_content"] ?? message["reasoning"]) ?? "";
            if (result.Content.Length > 0)
                onText?.Invoke(result.Content);
            if (result.Reasoning.Length > 0)
                onReasoning?.Invoke(result.Reasoning);
            if (message["tool_calls"] is JArray calls)
            {
                foreach (var call in calls)
                {
                    result.ToolCalls.Add(new ModelToolCall
                    {
                        Id = (string)call["id"],
                        Name = (string)call["function"]?["name"],
                        Arguments = (string)call["function"]?["arguments"] ?? "{}",
                    });
                }
            }
            return result;
        }

        private static async Task<AgentException> ErrorOfAsync(HttpResponseMessage response)
        {
            string body = null;
            try
            {
                body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
            {
            }

            string detail = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    detail = ErrorTextOf(JToken.Parse(body));
                }
                catch (JsonException)
                {
                    // Не JSON: покажем начало тела как есть.
                }
                detail = detail ?? Truncate(body.Trim(), ErrorBodyLimit);
            }

            string hint;
            switch ((int)response.StatusCode)
            {
                case 401:
                case 403:
                    hint = Loc.T("Проверьте ключ API и права доступа.");
                    break;
                case 404:
                    hint = Loc.T("Проверьте адрес API и имя модели.");
                    break;
                case 429:
                    hint = detail != null && detail.IndexOf("opencode.ai/go", StringComparison.OrdinalIgnoreCase) >= 0
                        ? Loc.T("Бесплатный лимит OpenCode Zen исчерпан. Для подписки OpenCode Go выберите в настройках шаблон «OpenCode Go».")
                        : Loc.T("Превышен лимит запросов или закончился баланс.");
                    break;
                case 400:
                case 422:
                    hint = Loc.T("Провайдер отклонил запрос; возможно, модель не поддерживает вызов инструментов.");
                    break;
                default:
                    hint = (int)response.StatusCode >= 500 ? Loc.T("Ошибка на стороне провайдера, повторите позже.") : "";
                    break;
            }
            return new AgentException((Loc.F("API модели ответил {0} {1}. {2}", (int)response.StatusCode, response.ReasonPhrase, hint) + (detail == null ? "" : "\n" + detail)).Trim(), false, null, (int)response.StatusCode);
        }

        /// <summary>Текст ошибки из тела ответа: {"error":{"message":..}}, {"error":".."} или {"message":..}.</summary>
        private static string ErrorTextOf(JToken json)
        {
            var obj = json as JObject;
            if (obj == null)
                return null;
            var error = obj["error"];
            if (error is JObject errorObject)
                return (string)errorObject["message"];
            if (error != null && error.Type == JTokenType.String)
                return (string)error;
            return obj["message"]?.Type == JTokenType.String ? (string)obj["message"] : null;
        }

        private static string Describe(Exception ex)
        {
            var parts = new List<string>();
            for (var current = ex; current != null; current = current.InnerException)
                parts.Add(current.Message);
            return string.Join(" → ", parts.Distinct());
        }

        private static string Truncate(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + "…";
    }
}
