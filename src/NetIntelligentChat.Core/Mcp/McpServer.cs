using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>Описание инструмента для tools/list.</summary>
    public sealed class McpToolDefinition
    {
        public McpToolDefinition(string name, string description, JObject inputSchema, bool readOnly)
        {
            Name = name;
            Description = description;
            InputSchema = inputSchema ?? new JObject { ["type"] = "object", ["properties"] = new JObject() };
            ReadOnly = readOnly;
        }

        public string Name { get; }
        public string Description { get; }
        public JObject InputSchema { get; }

        /// <summary>true: инструмент только читает данные. Остальные считаются изменяющими и скрываются в режиме «только чтение».</summary>
        public bool ReadOnly { get; }

        public JObject ToJson()
        {
            var json = new JObject
            {
                ["name"] = Name,
                ["description"] = Description,
                ["inputSchema"] = InputSchema.DeepClone(),
            };
            json["annotations"] = ReadOnly
                ? new JObject { ["readOnlyHint"] = true }
                : new JObject { ["readOnlyHint"] = false, ["destructiveHint"] = true };
            return json;
        }
    }

    /// <summary>Картинка из результата инструмента (страница документа, график). Модель с поддержкой изображений её увидит.</summary>
    public sealed class ToolImage
    {
        public ToolImage(string mimeType, byte[] data, string caption = null)
        {
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType;
            Data = data ?? throw new ArgumentNullException(nameof(data));
            Caption = caption;
        }

        public string MimeType { get; }
        public byte[] Data { get; }

        /// <summary>Подпись для модели: что на картинке и как читать координаты.</summary>
        public string Caption { get; }
    }

    /// <summary>Результат вызова инструмента: текст для модели, при необходимости картинки, и признак ошибки.</summary>
    public sealed class McpToolResult
    {
        private static readonly IReadOnlyList<ToolImage> NoImages = new ToolImage[0];

        private McpToolResult(string text, bool isError, bool isDeclined = false, IReadOnlyList<ToolImage> images = null)
        {
            Text = text;
            IsError = isError;
            IsDeclined = isDeclined;
            Images = images ?? NoImages;
        }

        public string Text { get; }
        public bool IsError { get; }

        /// <summary>Картинки результата. Встроенный агент передаёт их модели отдельным сообщением; модель без поддержки изображений их не получит.</summary>
        public IReadOnlyList<ToolImage> Images { get; }

        /// <summary>Пользователь не подтвердил действие (отклонил карточку или не ответил). Для модели это ошибка, в окне чата — нейтральная строка «отклонено», а не сбой.</summary>
        public bool IsDeclined { get; }

        public static McpToolResult Ok(object payload) =>
            new McpToolResult(payload as string ?? ToolJson.Serialize(payload), false);

        /// <summary>Успех с картинками: <paramref name="payload"/> описывает их текстом (размеры, масштаб, как читать координаты).</summary>
        public static McpToolResult OkWithImages(object payload, IEnumerable<ToolImage> images) =>
            new McpToolResult(payload as string ?? ToolJson.Serialize(payload), false, false, (images ?? Enumerable.Empty<ToolImage>()).ToList());

        public static McpToolResult Error(string message) => new McpToolResult(message, true);

        /// <summary>Действие не выполнено, потому что пользователь его не подтвердил.</summary>
        public static McpToolResult Refused(string message) => new McpToolResult(message, true, true);

        public JObject ToJson()
        {
            var content = new JArray(new JObject { ["type"] = "text", ["text"] = Text });
            foreach (var image in Images)
                content.Add(new JObject { ["type"] = "image", ["data"] = Convert.ToBase64String(image.Data), ["mimeType"] = image.MimeType });
            var json = new JObject { ["content"] = content };
            if (IsError)
                json["isError"] = true;
            return json;
        }
    }

    /// <summary>Единые настройки JSON для ответов инструментов: camelCase, без пустых полей, компактно (токены модели дороги).</summary>
    public static class ToolJson
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            // Ключи словарей (имена атрибутов Pilot) не трогаем: регистр в них значим.
            ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver
            {
                NamingStrategy = new Newtonsoft.Json.Serialization.CamelCaseNamingStrategy { ProcessDictionaryKeys = false },
            },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        public static string Serialize(object value) => JsonConvert.SerializeObject(value, Settings);
    }

    /// <summary>Поставщик инструментов для MCP-сервера. Набор может меняться во время работы (режим записи).</summary>
    public interface IMcpToolProvider
    {
        IReadOnlyList<McpToolDefinition> ListTools();

        Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation);

        /// <summary>Набор инструментов изменился: сессиям нужно отправить notifications/tools/list_changed.</summary>
        event EventHandler ToolsChanged;
    }

    /// <summary>
    /// Минимальный MCP-сервер (initialize, ping, tools/list, tools/call) на Newtonsoft.Json.
    /// Пакет ModelContextProtocol не используется: в общем AppDomain клиента Pilot у модулей конфликтуют версии библиотек.
    /// </summary>
    public sealed class McpServer
    {
        public const string DefaultProtocolVersion = "2025-06-18";

        private readonly IMcpToolProvider _tools;
        private readonly string _name;
        private readonly string _version;
        private readonly string _instructions;

        public McpServer(IMcpToolProvider tools, string name, string version, string instructions)
        {
            _tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _name = name;
            _version = version;
            _instructions = instructions;
        }

        /// <summary>Обрабатывает одно сообщение. Для запросов возвращает ответ, для уведомлений — null.</summary>
        public async Task<JObject> HandleAsync(JObject message, CancellationToken cancellation)
        {
            var method = (string)message["method"];
            var id = message["id"];
            if (method == null)
                return null;
            if (id == null || id.Type == JTokenType.Null)
                return null; // уведомления (notifications/initialized, notifications/cancelled) отвечать не требуют

            try
            {
                return JsonRpc.Result(id, await HandleRequestAsync(method, message["params"], cancellation).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                return JsonRpc.Error(id, RpcCodes.InternalError, "Запрос отменён");
            }
            catch (JsonRpcException ex)
            {
                return JsonRpc.Error(id, ex.Code, ex.Message, ex.Data);
            }
            catch (Exception ex)
            {
                return JsonRpc.Error(id, RpcCodes.InternalError, ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Обрабатывает запрос по методу. Протокольные ошибки — JsonRpcException.</summary>
        public async Task<JToken> HandleRequestAsync(string method, JToken parameters, CancellationToken cancellation)
        {
            switch (method)
            {
                case "initialize":
                    return Initialize(parameters as JObject);
                case "ping":
                    return new JObject();
                case "tools/list":
                    return new JObject { ["tools"] = new JArray(_tools.ListTools().Select(t => t.ToJson())) };
                case "tools/call":
                    return await CallAsync(parameters as JObject, cancellation).ConfigureAwait(false);
                default:
                    throw new JsonRpcException(RpcCodes.MethodNotFound, "Method not found: " + method);
            }
        }

        private JObject Initialize(JObject parameters)
        {
            var result = new JObject
            {
                ["protocolVersion"] = (string)parameters?["protocolVersion"] ?? DefaultProtocolVersion,
                ["capabilities"] = new JObject { ["tools"] = new JObject { ["listChanged"] = true } },
                ["serverInfo"] = new JObject { ["name"] = _name, ["version"] = _version },
            };
            if (!string.IsNullOrEmpty(_instructions))
                result["instructions"] = _instructions;
            return result;
        }

        private async Task<JObject> CallAsync(JObject parameters, CancellationToken cancellation)
        {
            var name = (string)parameters?["name"];
            if (string.IsNullOrEmpty(name))
                throw new JsonRpcException(RpcCodes.InvalidParams, "Не задано имя инструмента");
            var arguments = parameters["arguments"] as JObject ?? new JObject();
            try
            {
                var result = await _tools.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
                return result.ToJson();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Ошибка инструмента — это результат с isError, а не ошибка протокола: так модель увидит текст и сможет поправиться.
                return McpToolResult.Error("Ошибка инструмента " + name + ": " + ex.Message).ToJson();
            }
        }
    }
}
