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

    /// <summary>The model's answer to one chat/completions request, assembled from a stream or a whole response.</summary>
    public sealed class ModelResponse
    {
        public string Content { get; set; } = "";

        /// <summary>Reasoning (the field reasoning_content or reasoning). Some providers require it to be sent back in the next request together with the tool calls.</summary>
        public string Reasoning { get; set; } = "";

        public List<ModelToolCall> ToolCalls { get; } = new List<ModelToolCall>();
        public string FinishReason { get; set; }

        /// <summary>Token usage, if the provider sent it (the usage field). Needed only for the log.</summary>
        public int? PromptTokens { get; set; }
        public int? CompletionTokens { get; set; }
    }

    /// <summary>
    /// A client of an OpenAI-compatible chat/completions API: a streamed answer (SSE) with parsing of tool calls; if the server
    /// does not answer with a stream, it reads plain JSON. The key goes only into the Authorization header and never into error texts or the log.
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
                throw new AgentException(Loc.T("The model API address is not set. Open the chat settings and enter an address, for example https://api.openai.com/v1."));
            if (!trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                trimmed += "/chat/completions";
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new AgentException(Loc.F("The model API address is invalid: {0}", baseUrl));
            return uri;
        }

        /// <summary>The address of the model list: next to chat/completions, that is {base}/models.</summary>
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
            // Some providers (OpenCode) answer 400 without a conversation id: it is one for the whole run of the host, that is for one conversation.
            // A header of the same name from the settings takes precedence.
            var sessionHeader = ProviderPreset.SessionHeaderFor(_settings.BaseUrl);
            if (sessionHeader != null && !request.Headers.Contains(sessionHeader))
                request.Headers.TryAddWithoutValidation(sessionHeader, _sessionId);
        }

        /// <summary>
        /// The provider's model list (GET {base}/models). Not every provider has one: then it throws <see cref="AgentException"/>
        /// and the user types the model name by hand. Understands the OpenAI answer ({"data":[{"id":..}]}), an array and Ollama ({"models":[{"name":..}]}).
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
                    throw new AgentException(Loc.F("The provider did not answer within {0} s. Check the address, network and proxy.", (int)timeout.TotalSeconds));
                }
                catch (HttpRequestException ex)
                {
                    throw new AgentException(Loc.F("Could not connect to the model API: {0} Check the address, network and proxy.", Describe(ex)), false, ex);
                }

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        var error = await ErrorOfAsync(response).ConfigureAwait(false);
                        throw new AgentException(Loc.F("Could not get the model list. {0}", error.Message));
                    }
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    try
                    {
                        return ModelCatalog.OnlyChatModels(ParseModels(JToken.Parse(text)));
                    }
                    catch (JsonException)
                    {
                        throw new AgentException(Loc.T("The provider returned the model list in an unknown format. Type the model name manually."));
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

        /// <param name="effort">The reasoning effort (a request field that depends on the provider); null: do not send.</param>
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
            request.Headers.ExpectContinue = false; // otherwise .NET Framework sends Expect: 100-continue: an extra round trip, and some proxies answer 502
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
                    throw new AgentException(Loc.F("The model did not answer within {0} s. Check the API address, network and proxy.", (int)timeout.TotalSeconds));
                }
                catch (HttpRequestException ex)
                {
                    throw new AgentException(Loc.F("Could not connect to the model API: {0} Check the address, network and proxy.", Describe(ex)), false, ex);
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
                            throw new AgentException(Loc.F("The model stopped answering: no data for {0} s.", (int)timeout.TotalSeconds));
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
                        continue; // a service line of the provider
                    }

                    var error = chunk["error"];
                    if (error != null && error.Type != JTokenType.Null)
                        throw new AgentException(Loc.F("The model returned an error: {0}", (string)error["message"] ?? error.ToString(Formatting.None)));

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
                throw new AgentException(Loc.F("The model returned something that is not JSON: {0}", Truncate(text, ErrorBodyLimit)));
            }

            var error = json["error"];
            if (error != null && error.Type != JTokenType.Null)
                throw new AgentException(Loc.F("The model returned an error: {0}", (string)error["message"] ?? error.ToString(Formatting.None)));

            var choice = json["choices"]?.FirstOrDefault();
            var message = choice?["message"];
            var result = new ModelResponse { FinishReason = (string)choice?["finish_reason"] };
            ReadUsage(json, result);
            if (message == null)
                throw new AgentException(Loc.F("The model's reply has no message: {0}", Truncate(text, ErrorBodyLimit)));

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
                    // Not JSON: show the beginning of the body as is.
                }
                detail = detail ?? Truncate(body.Trim(), ErrorBodyLimit);
            }

            string hint;
            switch ((int)response.StatusCode)
            {
                case 401:
                case 403:
                    hint = Loc.T("Check the API key and access rights.");
                    break;
                case 404:
                    hint = Loc.T("Check the API address and the model name.");
                    break;
                case 429:
                    hint = detail != null && detail.IndexOf("opencode.ai/go", StringComparison.OrdinalIgnoreCase) >= 0
                        ? Loc.T("The free OpenCode Zen limit is used up. For an OpenCode Go subscription choose the “OpenCode Go” template in Settings.")
                        : Loc.T("The request limit was exceeded or the balance has run out.");
                    break;
                case 400:
                case 422:
                    hint = Loc.T("The provider rejected the request; perhaps the model does not support tool calls.");
                    break;
                default:
                    hint = (int)response.StatusCode >= 500 ? Loc.T("Provider-side error, try again later.") : "";
                    break;
            }
            return new AgentException((Loc.F("The model API answered {0} {1}. {2}", (int)response.StatusCode, response.ReasonPhrase, hint) + (detail == null ? "" : "\n" + detail)).Trim(), false, null, (int)response.StatusCode);
        }

        /// <summary>The error text from the response body: {"error":{"message":..}}, {"error":".."} or {"message":..}.</summary>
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
