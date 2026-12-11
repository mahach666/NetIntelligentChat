using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// Источник инструментов: подключаемый модуль приложения-хозяина (другой модуль Pilot, плагин Revit, свой компонент) отдаёт чату
    /// свои функции. Это путь для доверенного кода внутри процесса приложения; сервисы и программы на других языках подключаются
    /// серверами MCP (вкладка «Расширения» в настройках чата).
    /// <code>
    /// public sealed class ClashTools : IChatToolSource
    /// {
    ///     public string Id => "clash";
    ///     public string Title => "Коллизии";
    ///     public string Description => "Результаты проверки коллизий в модели.";
    ///     public void DescribeTools(IChatToolBuilder tools) => tools
    ///         .Read("list", "Список коллизий", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult&lt;object&gt;(Load()))
    ///         .Write("resolve", "Помечает коллизию решённой", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("Номер") }, "id"),
    ///                args => new ConfirmationRequest { Title = "пометить решённой", Lines = new[] { (string)args["id"] } },
    ///                (args, ct) => Task.FromResult&lt;object&gt;(Resolve((string)args["id"])));
    /// }
    /// // при запуске модуля:
    /// ChatToolSources.Register(new ClashTools());
    /// </code>
    /// Чат вызывает <see cref="DescribeTools"/> при создании каждой беседы (из фонового потока, без обращений к потоку интерфейса, метод должен
    /// быть быстрым и давать один и тот же набор инструментов), поэтому инструменты можно строить по текущему состоянию модуля.
    /// Сами инструменты тоже вызываются из фонового потока: что требует потока интерфейса приложения (SDK Pilot, API Revit), модуль переносит туда сам.
    /// Модуль и чат не обязаны делить сборку: они обмениваются только строками JSON через <see cref="SharedToolSources"/>, поэтому порядок
    /// загрузки модулей не важен, а модуль работает и там, где чата нет.
    /// </summary>
    public interface IChatToolSource
    {
        /// <summary>
        /// Короткий идентификатор: латинские строчные буквы, цифры и «-», начинается с буквы, 2–20 знаков. Он же префикс имён инструментов:
        /// инструмент «list» источника «clash» виден модели как «clash_list», поэтому чужие инструменты не перекрывают инструменты приложения.
        /// </summary>
        string Id { get; }

        /// <summary>Название для настроек и карточек подтверждения («Коллизии»).</summary>
        string Title { get; }

        /// <summary>Что даёт модуль и какие данные из него уходят модели: показывается пользователю в настройках и попадает в системный промпт (до 300 знаков).</summary>
        string Description { get; }

        /// <summary>Объявляет инструменты. Вызывается при создании беседы, пока пользователь включил источник в настройках.</summary>
        void DescribeTools(IChatToolBuilder tools);
    }

    /// <summary>
    /// Объявление инструментов источника. Устроено так, что инструмент записи нельзя объявить без карточки подтверждения:
    /// он скрыт в режиме «Только чтение», а в режиме записи выполняется только после того, как пользователь подтвердил <c>confirm</c>.
    /// </summary>
    public interface IChatToolBuilder
    {
        /// <summary>
        /// Инструмент только для чтения. <paramref name="name"/>: латиница, цифры, «_» и «-», до 40 знаков.
        /// <paramref name="run"/> возвращает строку или объект (он сериализуется в JSON); ошибку для модели выбросите как <see cref="Tools.ToolFailure"/>.
        /// </summary>
        IChatToolBuilder Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run);

        /// <summary>
        /// Инструмент записи: <paramref name="confirm"/> описывает, что предлагается сделать; чат показывает карточку «Подтвердить / Отклонить»
        /// и вызывает <paramref name="run"/> только после подтверждения.
        /// </summary>
        IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
            Func<JObject, CancellationToken, Task<object>> run);
    }
}
