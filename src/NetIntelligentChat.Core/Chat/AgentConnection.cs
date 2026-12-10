using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Ошибка агента с текстом для пользователя. Fatal: соединение с агентом потеряно, при следующем сообщении его нужно открыть заново.</summary>
    public sealed class AgentException : Exception
    {
        public AgentException(string message, bool fatal = false, Exception inner = null, int statusCode = 0) : base(message, inner)
        {
            Fatal = fatal;
            StatusCode = statusCode;
        }

        public bool Fatal { get; }

        /// <summary>HTTP-код ответа провайдера, если ошибка пришла от него (0: ошибка не от ответа).</summary>
        public int StatusCode { get; }
    }

    /// <summary>
    /// Агент, с которым говорит чат. Встроенный агент живёт в процессе клиента; внешние движки (OpenCode, Goose, свой)
    /// подключаются по ACP. Чат от вида агента не зависит: события и вопросы идут через <see cref="IChatSink"/>.
    /// </summary>
    public interface IAgentConnection : IDisposable
    {
        string DisplayName { get; }

        /// <summary>Агент готов принимать сообщения: встроенный настроен, внешний запущен и держит сессию.</summary>
        bool IsStarted { get; }

        /// <summary>Подготовка к работе: запуск и инициализация внешнего движка, проверка настроек встроенного. Бросает <see cref="AgentException"/>.</summary>
        Task StartAsync(CancellationToken cancellation);

        /// <summary>Один ход беседы. Возвращает причину остановки: end_turn, cancelled, max_turn_requests, refusal, max_tokens.</summary>
        Task<string> PromptAsync(string text, CancellationToken cancellation);

        /// <summary>Просит агента прервать текущий ход. Сам ход завершится с cancelled.</summary>
        void Cancel();

        /// <summary>Закрывает соединение. Следующий <see cref="StartAsync"/> начинает беседу заново.</summary>
        void Stop();

        /// <summary>Последние строки диагностики (stderr внешнего движка). Пусто у встроенного агента.</summary>
        string Diagnostics();
    }
}

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Агент, беседу которого можно сохранить и продолжить после перезапуска клиента (встроенный).</summary>
    public interface IRestorableAgent
    {
        /// <summary>Копия истории сообщений в формате OpenAI.</summary>
        Newtonsoft.Json.Linq.JArray ExportHistory();

        /// <summary>Загружает историю до первого сообщения. Прежняя история заменяется.</summary>
        void RestoreHistory(Newtonsoft.Json.Linq.JArray history);
    }
}
