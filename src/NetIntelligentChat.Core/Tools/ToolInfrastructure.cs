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
