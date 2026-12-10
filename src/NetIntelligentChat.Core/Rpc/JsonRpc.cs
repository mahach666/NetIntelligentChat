using System;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>Коды ошибок JSON-RPC 2.0 и наш код «приложение закрыто».</summary>
    public static class RpcCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;

        /// <summary>Канал к приложению закрыт: инструменты приложения недоступны. Код общий для моста и модуля.</summary>
        public const int HostClosed = -32001;
    }

    /// <summary>Сборка сообщений JSON-RPC 2.0. Один объект JSON на строку, без заголовков Content-Length (как в MCP и ACP по stdio).</summary>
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

        /// <summary>Запрос: есть и method, и id.</summary>
        public static bool IsRequest(JObject message) => message["method"] != null && message["id"] != null && message["id"].Type != JTokenType.Null;

        /// <summary>Уведомление: есть method, нет id.</summary>
        public static bool IsNotification(JObject message) => message["method"] != null && (message["id"] == null || message["id"].Type == JTokenType.Null);

        /// <summary>Ответ: есть id и result либо error, нет method.</summary>
        public static bool IsResponse(JObject message) => message["method"] == null && message["id"] != null && (message["result"] != null || message["error"] != null);

        /// <summary>Ключ для сопоставления ответа и запроса: числа и строки с одинаковым текстом не путаем.</summary>
        public static string Key(JToken id) => id == null ? "" : id.Type + ":" + id.ToString();
    }

    /// <summary>Ошибка, пришедшая от другой стороны в ответе JSON-RPC.</summary>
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
            var message = (string)error?["message"] ?? "Ошибка без описания";
            return new JsonRpcException(code, message, error?["data"]);
        }
    }
}
