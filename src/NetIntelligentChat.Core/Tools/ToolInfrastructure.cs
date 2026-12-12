using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>Набор инструментов, у которого есть подготовка (подключение к внешним серверам) и ресурсы, которые нужно освободить.</summary>
    public interface IToolSession : IMcpToolProvider, IDisposable
    {
        Task InitializeAsync(CancellationToken cancellation);
    }

    /// <summary>Поставщик, умеющий назвать вызов для пользователя («Файл: чтение C:\work\a.txt»).</summary>
    public interface IToolDescriber
    {
        /// <summary>Подпись вызова для окна чата или null, если поставщик не знает инструмента.</summary>
        string Describe(string toolName, JObject arguments);
    }

    /// <summary>Исключение инструмента с текстом для модели: попадает в ответ как ошибка и не роняет беседу.</summary>
    public sealed class ToolFailure : Exception
    {
        public ToolFailure(string message, bool declined = false) : base(message)
        {
            Declined = declined;
        }

        /// <summary>Причина отказа: пользователь не подтвердил действие. В окне чата это не ошибка.</summary>
        public bool Declined { get; }
    }

    /// <summary>Разбор аргументов инструмента.</summary>
    public static class ToolArgs
    {
        public static string Required(JObject args, string name)
        {
            var value = (string)args[name];
            if (string.IsNullOrWhiteSpace(value))
                throw new ToolFailure("Не указан аргумент «" + name + "».");
            return value;
        }

        public static string Optional(JObject args, string name) => (string)args[name];

        public static int Int(JObject args, string name, int fallback, int min, int max)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            int value;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                value = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (double)token));
            else if (!int.TryParse((string)token, out value))
                throw new ToolFailure("Аргумент «" + name + "» должен быть числом.");
            return Math.Max(min, Math.Min(max, value));
        }

        public static bool Bool(JObject args, string name, bool fallback = false)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            return token.Type == JTokenType.Boolean ? (bool)token : string.Equals((string)token, "true", StringComparison.OrdinalIgnoreCase);
        }

        public static JObject Schema(JObject properties, params string[] required) => new JObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JArray(required),
        };

        public static JObject Str(string description) => new JObject { ["type"] = "string", ["description"] = description };
        public static JObject Num(string description) => new JObject { ["type"] = "integer", ["description"] = description };
        public static JObject Flag(string description) => new JObject { ["type"] = "boolean", ["description"] = description };
    }

    /// <summary>
    /// Склеивает несколько поставщиков в один набор. Инструмент находится по имени; при совпадении имён побеждает тот, кто раньше в списке
    /// (Pilot всегда первым). Освобождает и подготавливает поставщиков, которые этого требуют.
    /// </summary>
    public sealed class CompositeToolProvider : IToolSession, IToolDescriber
    {
        private readonly IReadOnlyList<IMcpToolProvider> _providers;
        private readonly IReadOnlyCollection<IMcpToolProvider> _owned;
        private readonly Data.DataSetStore _dataSets;

        /// <param name="providers">Поставщики в порядке приоритета.</param>
        /// <param name="owned">Те из них, которыми владеет набор: они готовятся и освобождаются вместе с ним. Pilot-инструменты общие и сюда не входят.</param>
        public CompositeToolProvider(IReadOnlyList<IMcpToolProvider> providers, IReadOnlyCollection<IMcpToolProvider> owned = null, Data.DataSetStore dataSets = null)
        {
            _dataSets = dataSets;
            _providers = providers ?? throw new ArgumentNullException(nameof(providers));
            _owned = owned ?? new IMcpToolProvider[0];
            foreach (var provider in _providers)
                provider.ToolsChanged += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<McpToolDefinition>();
            foreach (var provider in _providers)
            {
                foreach (var tool in provider.ListTools())
                {
                    if (seen.Add(tool.Name))
                        result.Add(tool);
                }
            }
            return result;
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            foreach (var provider in _providers)
            {
                if (provider.ListTools().Any(t => t.Name == name))
                {
                    // Инструменты хозяина кладут большие выборки в наборы этой беседы через DataSetScope.
                    using (_dataSets != null ? Data.DataSetScope.Enter(_dataSets) : null)
                        return await provider.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
                }
            }
            // Инструменты записи в режиме «Только чтение» из списка убираются, поэтому вызов такого инструмента выглядит как вызов неизвестного.
            return McpToolResult.Error("Неизвестный инструмент: " + name + ". Если это инструмент записи, он скрыт в режиме «Только чтение»: скажи пользователю, что запись включается в списке «Режим» под полем ввода.");
        }

        public string Describe(string toolName, JObject arguments)
        {
            foreach (var provider in _providers)
            {
                if (provider is IToolDescriber describer && provider.ListTools().Any(t => t.Name == toolName))
                    return describer.Describe(toolName, arguments);
            }
            return null;
        }

        public async Task InitializeAsync(CancellationToken cancellation)
        {
            foreach (var provider in _owned.OfType<IToolSession>())
                await provider.InitializeAsync(cancellation).ConfigureAwait(false);
        }

        public void Dispose()
        {
            foreach (var provider in _owned.OfType<IDisposable>())
            {
                try
                {
                    provider.Dispose();
                }
                catch (Exception)
                {
                    // Освобождение не должно мешать закрытию чата.
                }
            }
        }
    }
}
