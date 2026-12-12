using System;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>JSON-RPC 2.0 error codes and our code "the application is closed".</summary>
    public static class RpcCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;

        /// <summary>The channel to the application is closed: the application's tools are unavailable. The code is shared by the bridge and the module.</summary>
        public const int HostClosed = -32001;
    }

    /// <summary>Building JSON-RPC 2.0 messages. One JSON object per line, no Content-Length headers (as in MCP and ACP over stdio).</summary>
    public static class JsonRpc
    {
        public static JObject Request(long id, string method, JToken parameters = null)
        {
            var message = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters != null)
                message["params"] = parameters;
            return message;
        }

        public static JObject Notification(string method, JToken parameters = null)
        {
            var message = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters != null)
                message["params"] = parameters;
            return message;
        }

        public static JObject Result(JToken id, JToken result) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result ?? new JObject() };

        public static JObject Error(JToken id, int code, string message, JToken data = null)
        {
            var error = new JObject { ["code"] = code, ["message"] = message };
            if (data != null)
                error["data"] = data;
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error };
        }

        /// <summary>A request: has both method and id.</summary>
        public static bool IsRequest(JObject message) => message["method"] != null && message["id"] != null && message["id"].Type != JTokenType.Null;

        /// <summary>A notification: has method, no id.</summary>
        public static bool IsNotification(JObject message) => message["method"] != null && (message["id"] == null || message["id"].Type == JTokenType.Null);

        /// <summary>A response: has id and result or error, no method.</summary>
        public static bool IsResponse(JObject message) => message["method"] == null && message["id"] != null && (message["result"] != null || message["error"] != null);

        /// <summary>A key for matching a response to a request: numbers and strings with the same text are not confused.</summary>
        public static string Key(JToken id) => id == null ? "" : id.Type + ":" + id.ToString();
    }

    /// <summary>An error that came from the other side in a JSON-RPC response.</summary>
    public sealed class JsonRpcException : Exception
    {
        public JsonRpcException(int code, string message, JToken data = null) : base(message)
        {
            Code = code;
            Data = data;
        }

        public int Code { get; }

        public new JToken Data { get; }

        public static JsonRpcException FromError(JToken error)
        {
            var code = (int?)error?["code"] ?? RpcCodes.InternalError;
            var message = (string)error?["message"] ?? "Error without a description";
            return new JsonRpcException(code, message, error?["data"]);
        }
    }
}
