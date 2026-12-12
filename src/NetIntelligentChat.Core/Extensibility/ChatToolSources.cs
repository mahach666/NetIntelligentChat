namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// Короткий путь для модулей приложения: <c>ChatToolSources.Register(new MyTools());</c> при запуске модуля.
    /// Работает при любом порядке загрузки модулей и когда чата в приложении нет (запись просто никого не ждёт).
    /// Источник становится виден чату через <see cref="SharedToolSources"/>: без общей сборки, только строки JSON.
    /// </summary>
    public static class ChatToolSources
    {
        /// <summary>Регистрирует (или заменяет) источник. Пользователь включает его в настройках чата.</summary>
        /// <exception cref="System.ArgumentException">Недопустимый идентификатор или нет названия.</exception>
        public static void Register(IChatToolSource source) => SharedToolSources.Publish(source);

        /// <summary>Снимает источник (модуль выгружается). false: такого источника не было.</summary>
        public static bool Unregister(string id) => SharedToolSources.Unpublish(id);
    }
}
