using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>A tool description for tools/list.</summary>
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

        /// <summary>true: the tool only reads data. The others count as changing and are hidden in read only mode.</summary>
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
            // The claude program puts a result over 50 000 characters into a file and gives the model only its path, and here the model cannot open files.
            // Tools limit their results themselves; 500 000 is the most the program accepts.
            json["_meta"] = new JObject { ["anthropic/maxResultSizeChars"] = 500000 };
            return json;
        }
    }

    /// <summary>An image from a tool result (a document page, a chart). A model that supports images will see it.</summary>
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

        /// <summary>A caption for the model: what is in the image and how to read the coordinates.</summary>
        public string Caption { get; }
    }

    /// <summary>The result of a tool call: text for the model, images if needed, and the error flag.</summary>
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

        /// <summary>The images of the result. The built-in agent passes them to the model in a separate message; a model without image support will not get them.</summary>
        public IReadOnlyList<ToolImage> Images { get; }

        /// <summary>The user did not confirm the action (rejected the card or did not answer). For the model it is an error, in the chat window a neutral "declined" line, not a failure.</summary>
        public bool IsDeclined { get; }

        public static McpToolResult Ok(object payload) =>
            new McpToolResult(payload as string ?? ToolJson.Serialize(payload), false);

        /// <summary>Success with images: <paramref name="payload"/> describes them in text (sizes, scale, how to read the coordinates).</summary>
        public static McpToolResult OkWithImages(object payload, IEnumerable<ToolImage> images) =>
            new McpToolResult(payload as string ?? ToolJson.Serialize(payload), false, false, (images ?? Enumerable.Empty<ToolImage>()).ToList());

        public static McpToolResult Error(string message) => new McpToolResult(message, true);

        /// <summary>The action was not carried out because the user did not confirm it.</summary>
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

    /// <summary>Common JSON settings for tool results: camelCase, no empty fields, compact (model tokens are expensive).</summary>
    public static class ToolJson
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            // Dictionary keys (the application's attribute names) are left alone: their case is significant.
            ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver
            {
                NamingStrategy = new Newtonsoft.Json.Serialization.CamelCaseNamingStrategy { ProcessDictionaryKeys = false },
            },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        public static string Serialize(object value) => JsonConvert.SerializeObject(value, Settings);
    }

    /// <summary>A tool provider for the MCP server. The set may change while running (the write mode).</summary>
    public interface IMcpToolProvider
    {
        IReadOnlyList<McpToolDefinition> ListTools();

        Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation);

        /// <summary>The tool set changed: sessions need to be sent notifications/tools/list_changed.</summary>
        event EventHandler ToolsChanged;
    }

    /// <summary>
    /// A minimal MCP server (initialize, ping, tools/list, tools/call) on Newtonsoft.Json.
    /// The ModelContextProtocol package is not used: in a host's shared AppDomain the library versions of different modules conflict.
    /// </summary>
    public sealed class McpServer
    {
        public const string DefaultProtocolVersion = "2025-06-18";

        private readonly IMcpToolProvider _tools;
        private readonly string _name;
        private readonly string _version;
        private readonly string _instructions;
        private readonly bool _toolsListChanged;

        // The claude program sends its own id of the call along; its message stream names the call by the same id.
        private const string CallId = "claudecode/toolUseId";
        private readonly ConcurrentDictionary<string, bool> _declined = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        /// <param name="toolsListChanged">Whether the handshake advertises tools/list change notifications. A transport without an event stream passes false.</param>
        public McpServer(IMcpToolProvider tools, string name, string version, string instructions, bool toolsListChanged = true)
        {
            _tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _name = name;
            _version = version;
            _instructions = instructions;
            _toolsListChanged = toolsListChanged;
        }

        /// <summary>
        /// Whether the user did not confirm this call of the claude program. MCP knows only success and error, so the program reports a refusal as an error.
        /// The id is forgotten by the question.
        /// </summary>
        public bool TakeDeclined(string callId) => _declined.TryRemove(callId, out _);

        /// <summary>Handles one message. For requests it returns the response, for notifications null.</summary>
        public async Task<JObject> HandleAsync(JObject message, CancellationToken cancellation)
        {
            var method = (string)message["method"];
            var id = message["id"];
            if (method == null)
                return null;
            if (id == null || id.Type == JTokenType.Null)
                return null; // notifications (notifications/initialized, notifications/cancelled) need no answer

            try
            {
                return JsonRpc.Result(id, await HandleRequestAsync(method, message["params"], cancellation).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                return JsonRpc.Error(id, RpcCodes.InternalError, "Request cancelled");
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

        /// <summary>Handles a request by method. Protocol errors are JsonRpcException.</summary>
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
                ["capabilities"] = new JObject { ["tools"] = new JObject { ["listChanged"] = _toolsListChanged } },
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
                throw new JsonRpcException(RpcCodes.InvalidParams, "The tool name is not set");
            var arguments = parameters["arguments"] as JObject ?? new JObject();
            try
            {
                var result = await _tools.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
                if (result.IsDeclined && (parameters["_meta"] as JObject)?[CallId] is JValue id && id.Value is string callId)
                    _declined[callId] = true;
                return result.ToJson();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A tool error is a result with isError, not a protocol error: that way the model sees the text and can correct itself.
                return McpToolResult.Error("Tool error " + name + ": " + ex.Message).ToJson();
            }
        }
    }
}
