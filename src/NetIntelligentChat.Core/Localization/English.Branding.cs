using System;

namespace NetIntelligentChat.Core.Localization
{
    internal static partial class English
    {
        private static void AddBranding(Action<string, string> add)
        {
            add("Спросите агента…", "Ask the agent…");
            add("Чем помочь?", "How can I help?");
            add("Агент работает от вашего имени и видит только то, что доступно вам.", "The agent works on your behalf and sees only what is available to you.");
            add("Контекст", "Context");
            add("контекст", "context");
            add("Приложение", "Application");
            add("Агент видит данные приложения от имени вошедшего пользователя.", "The agent sees the application data on behalf of the signed-in user.");
            add("Запись включена: агент сможет менять данные. Каждое изменение подтверждается карточкой.", "Writing is on: the agent can change data. Every change is confirmed with a card.");
            add("Режим «Только чтение»: инструменты записи недоступны агенту.", "“Read only” mode: the agent has no write tools.");
            add("Любая запись выполняется только после вашего подтверждения.", "Any write happens only after your confirmation.");
            add("Где чат разрешён (имена через запятую; пусто: везде)", "Where the chat is allowed (names separated by commas; empty: everywhere)");
            add("Встроенный агент (внутри приложения, без внешних программ)", "Built-in agent (inside the application, no external programs)");
            add("Чат отключён для «{0}». Разрешены: {1}.", "The chat is disabled for “{0}”. Allowed: {1}.");
        }
    }
}
