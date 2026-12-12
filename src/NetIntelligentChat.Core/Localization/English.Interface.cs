using System;

namespace NetIntelligentChat.Core.Localization
{
    internal static partial class English
    {
        private static void AddInterface(Action<string, string> add)
        {
            add("Режим", "Mode");
            add("переключить", "switch");
            add("Только чтение", "Read only");
            add("Агент смотрит и считает, но ничего не меняет. Инструменты записи ему не видны.", "The agent looks things up and calculates but changes nothing. Write tools are hidden from it.");
            add("С подтверждением", "Ask first");
            add("Агент предлагает изменения, вы подтверждаете каждое карточкой в этом окне.", "The agent proposes changes and you confirm each one with a card in this window.");
            add("Без подтверждений", "No confirmations");
            add("Агент меняет данные сразу, без карточек. Опасные действия приложение подтверждает всё равно. Не сохраняется: после перезапуска чат вернётся к обычному режиму.", "The agent changes data right away, with no cards. The application still asks about dangerous actions. Not saved: after a restart the chat goes back to the normal mode.");
            add("Режим «Без подтверждений»: агент меняет данные сразу, карточки не показываются (опасные действия приложение подтверждает всё равно). Вернуться к подтверждению можно в списке «Режим» или клавишей Shift+Tab.", "“No confirmations” mode: the agent changes data right away and no cards are shown (the application still asks about dangerous actions). Switch back in the Mode list or with Shift+Tab.");
            add("Режим доступа", "Access mode");
            add("Shift+Tab: переключить режим.", "Shift+Tab switches the mode.");
            add("выбрано", "selected");
            add("Рассуждение модели", "Model effort");
            add("Авто", "Auto");
            add("Как решит модель или провайдер: параметр не отправляется.", "Left to the model or provider: the parameter is not sent.");
            add("Низкое", "Low");
            add("Быстрее и дешевле: модель рассуждает коротко.", "Faster and cheaper: the model reasons briefly.");
            add("Среднее", "Medium");
            add("Баланс скорости и качества.", "A balance of speed and quality.");
            add("Высокое", "High");
            add("Дольше и дороже: для сложных вопросов и разбора данных.", "Slower and costlier: for hard questions and data analysis.");
            add("Максимальное", "Maximum");
            add("Самое долгое рассуждение. Принимают не все модели.", "The longest reasoning. Not every model accepts it.");
            add("Рассуждение: авто (параметр не отправляется).", "Effort: auto (the parameter is not sent).");
            add("Рассуждение: {0}. Применится к следующему ответу.", "Effort: {0}. It applies to the next answer.");
            add("Рассуждение", "Effort");
            add("Сколько модель «думает» перед ответом (effort). Не все модели и провайдеры учитывают этот параметр: если провайдер его отклонит, чат отправит запрос без него.", "How much the model “thinks” before answering (effort). Not every model or provider honours it: if the provider rejects it, the chat sends the request without it.");
            add("В запросе был указан effort «{0}». Если ошибка из-за него, выберите «Авто» в списке effort под полем ввода.", "The request carried effort “{0}”. If it caused the error, choose “Auto” in the effort list under the input box.");
            add("Модель «{0}» не приняла effort «{1}», ответ получен без него. В этом чате он больше не отправляется.", "Model “{0}” did not accept effort “{1}”, so the answer was requested without it. It will not be sent again in this chat.");
        }
    }
}
