using System;

namespace NetIntelligentChat.Core.Localization
{
    internal static partial class English
    {
        private static void AddTools(Action<string, string> add)
        {
            add("Файлы: список {0}", "Files: list {0}");
            add("Файлы: чтение {0}", "Files: read {0}");
            add("Файлы: поиск «{0}» в {1}", "Files: search “{0}” in {1}");
            add("Файлы: запись {0}", "Files: write {0}");
            add("Файлы: правка {0}", "Files: edit {0}");
            add("Файл: {0}", "File: {0}");
            add("Перезапись существующего файла ({0} байт).", "Overwriting an existing file ({0} bytes).");
            add("Новый файл.", "New file.");
            add("Размер нового содержимого: {0} байт, строк: {1}.", "New content size: {0} bytes, {1} lines.");
            add("Начало содержимого:", "Beginning of the content:");
            add("Записать файл на диск", "Write a file to disk");
            add("Замен: {0}.", "Replacements: {0}.");
            add("Было:", "Before:");
            add("Станет:", "After:");
            add("Изменить файл на диске", "Edit a file on disk");
            add("  … ещё строк: {0}", "  … more lines: {0}");
            add("Набор: просмотр {0}", "Set: view {0}");
            add("списка", "the list");
            add("Набор: преобразование {0}", "Set: transform {0}");
            add("Набор: загрузка {0}", "Set: load {0}");
            add("Набор: выгрузка в {0}", "Set: export to {0}");
            add("Записать таблицу в файл", "Write the table to a file");
            add("Формат: {0}, строк: {1}, колонок: {2}.", "Format: {0}, rows: {1}, columns: {2}.");
            add("Колонки: {0}", "Columns: {0}");
            add("Сеть: {0}", "Network: {0}");
            add("Узел: {0}", "Host: {0}");
            add("Адрес: {0}", "Address: {0}");
            add("Сам адрес и параметры в нём уйдут на этот узел. Подтверждение действует на узел до конца чата.", "The address and its parameters will be sent to this host. The confirmation applies to the host until the end of the chat.");
            add("Открыть адрес в сети", "Open an address on the network");
            add("Расширение «{0}» пропущено: это локальная программа, а запуск локальных серверов выключен в настройках чата.", "Extension “{0}” was skipped: it is a local program, and starting local servers is turned off in the chat settings.");
            add("не ответил за {0} с", "did not answer within {0} s");
            add("Расширение «{0}» не подключилось: {1}", "Extension “{0}” did not connect: {1}");
            add("Расширение {0}: {1}", "Extension {0}: {1}");
            add("Сервер: {0}", "Server: {0}");
            add(" (локальная программа)", " (local program)");
            add("Инструмент: {0}", "Tool: {0}");
            add("Аргументы: {0}", "Arguments: {0}");
            add("Вызвать инструмент расширения", "Call an extension tool");
            add("Ответ остановлен.", "The answer was stopped.");
            add("Ответ оборван: модель достигла предела длины.", "The answer was cut off: the model reached its length limit.");
            add("Модель отказалась отвечать на этот запрос.", "The model declined to answer this request.");
            add("готово", "done");
            add("ошибка", "error");
            add("отклонено", "declined");
            add("ожидает", "waiting");
            add("выполняется…", "running…");
            add("Сегодня", "Today");
            add("Вчера", "Yesterday");
            add("На этой неделе", "This week");
            add("Ранее", "Earlier");
            add("«{0}» не ответил за {1} с. Проверьте настройки и ключи провайдера.", "“{0}” did not answer within {1} s. Check the provider settings and keys.");
            add("Слой совместимости с OpenAI; часть возможностей Claude через него недоступна.", "OpenAI compatibility layer; some Claude features are not available through it.");
            add("Слой совместимости с OpenAI.", "OpenAI compatibility layer.");
            add("Один ключ ко многим моделям.", "One key for many models.");
            add("Подписка OpenCode Go: ключ из консоли OpenCode. Заголовок x-opencode-session чат отправляет сам.", "OpenCode Go subscription: the key comes from the OpenCode console. The chat sends the x-opencode-session header itself.");
            add("Оплата по использованию. Бесплатные модели Zen дают ошибку лимита; для подписки Go выберите шаблон «OpenCode Go».", "Pay as you go. Free Zen models return a limit error; for a Go subscription choose the “OpenCode Go” template.");
            add("Модель должна поддерживать инструменты (tools).", "The model must support tools.");
            add("Встроенный агент", "Built-in agent");
            add("Свой движок", "Custom engine");
            add("Не задан адрес API модели. Откройте настройки чата и укажите адрес, например https://api.openai.com/v1.", "The model API address is not set. Open the chat settings and enter an address, for example https://api.openai.com/v1.");
            add("Список моделей получить не удалось. {0}", "Could not get the model list. {0}");
            add("Провайдер вернул список моделей в неизвестном формате. Введите имя модели вручную.", "The provider returned the model list in an unknown format. Type the model name manually.");
            add("Проверьте ключ API и права доступа.", "Check the API key and access rights.");
            add("Проверьте адрес API и имя модели.", "Check the API address and the model name.");
            add("Бесплатный лимит OpenCode Zen исчерпан. Для подписки OpenCode Go выберите в настройках шаблон «OpenCode Go».", "The free OpenCode Zen limit is used up. For an OpenCode Go subscription choose the “OpenCode Go” template in Settings.");
            add("Превышен лимит запросов или закончился баланс.", "The request limit was exceeded or the balance has run out.");
            add("Провайдер отклонил запрос; возможно, модель не поддерживает вызов инструментов.", "The provider rejected the request; perhaps the model does not support tool calls.");
            add("Ошибка на стороне провайдера, повторите позже.", "Provider-side error, try again later.");
            add("Адрес API модели некорректен: {0}", "The model API address is invalid: {0}");
            add("Провайдер не ответил за {0} с. Проверьте адрес, сеть и прокси.", "The provider did not answer within {0} s. Check the address, network and proxy.");
            add("Не удалось подключиться к API модели: {0} Проверьте адрес, сеть и прокси.", "Could not connect to the model API: {0} Check the address, network and proxy.");
            add("Модель не ответила за {0} с. Проверьте адрес API, сеть и прокси.", "The model did not answer within {0} s. Check the API address, network and proxy.");
            add("Модель перестала отвечать: нет данных {0} с.", "The model stopped answering: no data for {0} s.");
            add("Модель вернула ошибку: {0}", "The model returned an error: {0}");
            add("Модель вернула не JSON: {0}", "The model returned something that is not JSON: {0}");
            add("В ответе модели нет сообщения: {0}", "The model's reply has no message: {0}");
            add("API модели ответил {0} {1}. {2}", "The model API answered {0} {1}. {2}");
            add("Не указана модель. Выберите модель под полем ввода или в настройках, например gpt-4.1 или deepseek-chat.", "No model is set. Choose a model under the input box or in Settings, for example gpt-4.1 or deepseek-chat.");
            add("Модель «{0}» не приняла изображение: похоже, она не умеет читать картинки. В этом чате картинки больше не отправляются; выберите модель с поддержкой изображений, если они нужны.", "Model “{0}” did not accept the image: it seems unable to read pictures. Pictures are no longer sent in this chat; choose a model with image support if you need them.");
            add("Достигнут предел шагов за один ответ ({0}). Напишите «продолжай», если нужно двигаться дальше.", "The step limit for one answer was reached ({0}). Type “continue” if the work should go on.");
            add("Не удалось запустить движок: {0}", "Could not start the engine: {0}");
            add("Движок перезапущен: контекст прежней беседы потерян.", "The engine was restarted: the earlier conversation context is lost.");
            add("Движок не запущен.", "The engine is not running.");
            add("Движок завершился во время ответа.", "The engine exited during the answer.");
            add("Движок вернул ошибку: {0}", "The engine returned an error: {0}");
            add("Движок не принял выбор модели «{0}», используется модель по умолчанию.", "The engine did not accept the model choice “{0}”, the default model is used.");
            add("Встроенный агент работает внутри клиента и не запускается как внешний процесс.", "The built-in agent runs inside the client and is not started as an external process.");
            add("Неизвестный движок в настройках: {0}", "Unknown engine in settings: {0}");
            add("{0} не найден в PATH и привычных папках установки. Установите движок и укажите путь к нему в настройках чата.", "{0} was not found in PATH or the usual install folders. Install the engine and set its path in the chat settings.");
            add("{0}: файл не найден по пути из настроек: {1}", "{0}: file not found at the path from the settings: {1}");
            add("Наложение конфигурации OpenCode: некорректный JSON ({0})", "OpenCode configuration overlay: invalid JSON ({0})");
            add("Для режима «Свой движок» укажите в настройках путь к исполняемому файлу ACP-движка.", "For the “Custom engine” mode, set the path to the ACP engine executable in Settings.");
            add("Свой движок: файл не найден по пути из настроек: {0}", "Custom engine: file not found at the path from the settings: {0}");
        }
    }
}
