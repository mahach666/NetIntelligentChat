using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Demo
{
    /// <summary>
    /// Образец «подключаемого модуля»: другой компонент приложения отдаёт чату свои инструменты через <see cref="IChatToolSource"/>.
    /// Регистрируется одной строкой при запуске (см. Program.cs); в настройках чата («Доступ → Подключённые модули») его нужно включить.
    /// </summary>
    internal sealed class DemoToolSource : IChatToolSource
    {
        private readonly List<string> _memory = new List<string>();

        public string Id => "calc";

        public string Title => "Калькулятор";

        public string Description => "Складывает числа и запоминает результаты. Нужен, чтобы посмотреть, как подключается чужой модуль.";

        public void DescribeTools(IChatToolBuilder tools)
        {
            tools
                .Read("sum", "Сумма двух чисел.",
                    ToolArgs.Schema(new JObject { ["a"] = ToolArgs.Num("Первое число"), ["b"] = ToolArgs.Num("Второе число") }, "a", "b"),
                    (args, ct) => Task.FromResult<object>(new { sum = ToolArgs.Int(args, "a", 0, int.MinValue, int.MaxValue) + ToolArgs.Int(args, "b", 0, int.MinValue, int.MaxValue) }))
                .Read("recall", "Что модуль запомнил раньше.", ToolArgs.Schema(new JObject()),
                    (args, ct) => Task.FromResult<object>(_memory.ToArray()))
                .Write("remember", "Запоминает текст в модуле.",
                    ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Что запомнить") }, "text"),
                    args => new ConfirmationRequest { Title = "запомнить", Lines = new[] { ToolArgs.Required(args, "text") } },
                    (args, ct) =>
                    {
                        _memory.Add(ToolArgs.Required(args, "text"));
                        return Task.FromResult<object>(new { ok = true, total = _memory.Count });
                    });
        }
    }
}
