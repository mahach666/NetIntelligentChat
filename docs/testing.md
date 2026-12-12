# Тестирование

## Автотесты

```
dotnet test tests/NetIntelligentChat.Core.Tests -c Release
```

Идут на net8.0, на Linux и Windows, без приложения и сети. Проверяют режимы доступа, effort (в том числе повтор без effort при отказе провайдера), выбор языка и таблицу переводов (`AccessAndEffortTests`, `LocalizationTests`), JSON-RPC, MCP-сервер, встроенный агент с поддельным HTTP, сеанс с ACP-движком (поддельный движок `NetIntelligentChat.FakeEngine`), настройки и шифрование, историю, файлы и сеть, расширения MCP, промпты, а также API хозяина: профиль, `ToolSet`, настройки первого запуска, модули (`HostApiTests`).

Проверка, что без внешних движков всё собирается:

```
dotnet build src/NetIntelligentChat.Demo -c Release -p:NicWithExternalEngines=false -warnaserror
```

## Снимки интерфейса

`tests/NetIntelligentChat.UiPreview` строит окна на базе пробного приложения и рисует их в PNG (светлая и тёмная тема: пустой экран, беседа, выбор модели, настройки, узкое окно). Запускается на Windows в CI: ошибка стилей или построения окна даёт ненулевой код возврата. Сверх этого строятся списки «Режим» и «Effort», окна на английском (`en-*`), переключение языка в открытом чате (`language-switch`, беседа и текст в поле ввода должны сохраниться) и проверка, что на английском в окне не осталось кириллицы (`Untranslated.cs`: обход логического и визуального дерева, всплывающих окон, подсказок и AutomationName). Снимки лежат в артефакте `ui-preview` и в журнале шага (`##PNG-BEGIN … ##PNG-END`, base64), чтобы их можно было прочитать без скачивания.

## Автоматизация окна

Элементы окна отдают AutomationId с префиксом хозяина (`ChatProfile.AutomationPrefix`, по умолчанию `NetChat`): `…Input`, `…Send`, `…Stop`, `…New`, `…Settings`, `…Mode` (кнопка режима; пункты списка `…ModeRead`, `…ModeWrite`, `…ModeAuto` появляются после её нажатия, поэтому клик двухшаговый), `…Effort`, `…Approve`, `…Reject`, `…Sidebar`, `…List`, `…Model` (окно выбора модели: `…ModelSearch`, `…ModelItem`) и другие. Панель вкладок окна настроек отдаёт содержимое выбранной вкладки в UI Automation (у ContentPresenter шаблона задано имя `PART_SelectedContentHost`). Полный перечень в `src/NetIntelligentChat.Wpf/UiIds.cs`, менять их значит ломать автотесты хозяев.
