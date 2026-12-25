# Журнал: UX настольной программы

План: [2026-12-25-desktop-ux.md](2026-12-25-desktop-ux.md). Находки: [01a-findings.md](../../ux-workflow/desktop-ux/01a-findings.md).

## Волна 0, задача 0.1 — проверка спорного нажатием (2026-12-25)

**Вывод по `chat-8`: «Enter не отправляет никогда».** Ни в свободном состоянии, ни при занятом агенте: вместо отправки вставляется перевод строки. Задачу 2.2 начинать с этого.

### Чем проверялось

- Живое окно `freehand-desktop` (Debug, сборка без предупреждений) из worktree. Headless не использовался.
- Нажатия и щелчки посылались своему процессу сообщениями Win32 (`PostMessage`, `WM_KEYDOWN`/`WM_CHAR`/`WM_LBUTTONDOWN`); Shift — через `SetKeyboardState`. Снимки — `PrintWindow`, всплывающие окна накладываются на главное. Физическая клавиатура не использовалась.
- `FREEHAND_HOME` и папка проекта — временные; `~/.freehand` не трогался. Запуск: `--no-mcp --no-memory --base-url http://127.0.0.1:48123/v1`.
- Вместо модели — временный подставной OpenAI-совместимый сервер: отвечает «Готово.», умеет «зависнуть» и попросить `file_access_write` (так получена карточка одобрения).

### Наблюдения

Все пути снимков — относительно `docs/ux-workflow/desktop-ux/screens/w0/`.

| № | Находки | Наблюдение | Шаги | Снимки |
|---|---|---|---|---|
| 1 | `chat-8` | **Наблюдал, шире, чем в находке.** Enter в свободном состоянии вставляет перевод строки, сообщение не уходит. Shift+Enter — тоже перевод строки. Пока агент занят (выполняет этап; ждёт одобрения инструмента) — Enter и Shift+Enter так же переносят строку. Кнопка «Отправить» работает. | Щёлкнуть поле, набрать `hello one`, Enter; набрать `aaa`, Shift+Enter, `bbb`, Enter, `ccc`; нажать «Отправить». Затем при занятом агенте повторить Enter и Shift+Enter. | [набрано](../../ux-workflow/desktop-ux/screens/w0/01-chat8-typed.png), [Enter](../../ux-workflow/desktop-ux/screens/w0/02-chat8-enter-idle.png), [Shift+Enter](../../ux-workflow/desktop-ux/screens/w0/03-chat8-shift-enter.png), [кнопка](../../ux-workflow/desktop-ux/screens/w0/04-chat8-button-send.png), [занят, Enter](../../ux-workflow/desktop-ux/screens/w0/05-chat8-busy-enter.png), [занят, Shift+Enter](../../ux-workflow/desktop-ux/screens/w0/06-chat8-busy-shift-enter.png) |
| 2 | `chat-1` | **Наблюдал с поправкой.** Однострочный черновик: «вверх» заменяет его записью истории, «вниз» оставляет пустое поле — черновик потерян. Перенесённый по ширине: со **второй** видимой строки «вверх» только двигает курсор, текст цел; с **первой** видимой строки — заменяет весь черновик записью истории. Утверждение находки «нажатие вверх для перехода на предыдущую строку заменяет текст» не подтвердилось. | При непустой истории набрать `my draft`, «вверх», «вниз». Набрать длинный текст в две видимые строки, «вверх», поставить метку `^`, ещё «вверх». | [до](../../ux-workflow/desktop-ux/screens/w0/07-chat1-single-before.png), [вверх](../../ux-workflow/desktop-ux/screens/w0/08-chat1-single-up.png), [вниз](../../ux-workflow/desktop-ux/screens/w0/09-chat1-single-down.png), [длинный](../../ux-workflow/desktop-ux/screens/w0/10-chat1-wrapped-before.png), [курсор на строке выше](../../ux-workflow/desktop-ux/screens/w0/11-chat1-wrapped-up.png), [первая строка: текст заменён](../../ux-workflow/desktop-ux/screens/w0/12-chat1-wrapped-up-first-line.png) |
| 3 | `shell-3`, `system-7` | **Наблюдал частично.** Esc в поле «Описание» агента — выбрасывает из настроек в чат; правка сохраняется в памяти и видна по возвращении. Esc при раскрытом списке «Куда сохранить» (редактор MCP) — выбрасывает в чат; по возвращении список закрыт, редактор остался открыт со введённым. Редактор MCP по Esc не закрывается. Esc в контекстном меню сессии — **закрывает только меню**, из настроек не выбрасывает. | Настройки → Агенты → поле «Описание», Esc. Настройки → MCP → «Добавить MCP», раскрыть список, Esc, вернуться в настройки. Правый щелчок по сессии, Esc. | [поле до](../../ux-workflow/desktop-ux/screens/w0/16-esc-designer-field-before.png), [после](../../ux-workflow/desktop-ux/screens/w0/17-esc-designer-field-after.png), [возврат](../../ux-workflow/desktop-ux/screens/w0/18-esc-designer-return.png), [список](../../ux-workflow/desktop-ux/screens/w0/19-esc-combo-open.png), [после Esc](../../ux-workflow/desktop-ux/screens/w0/20-esc-combo-after.png), [редактор по возвращении](../../ux-workflow/desktop-ux/screens/w0/21-esc-mcp-return.png), [меню](../../ux-workflow/desktop-ux/screens/w0/22-esc-context-open.png), [меню после Esc](../../ux-workflow/desktop-ux/screens/w0/23-esc-context-after.png) |
| 4 | `shell-7` | **Не наблюдал на 1366×768** — экран проверки 2560×1440, DPI 96. Замерено: окно открывается 1456×979 (клиентская часть 1440×940), это больше 1366×768 по обеим сторонам. Как его разместит система на малом экране, не проверено. | Запустить, измерить прямоугольник окна. | [запуск](../../ux-workflow/desktop-ux/screens/w0/00-start.png) |
| 5 | `system-8`, `chat-10` | **Наблюдал.** Рамка фокуса видна (белый прямоугольник) на меню настроек, кнопках шапки, кнопке «Настройки» и карточке одобрения. Порядок прямой: меню настроек сверху вниз; кнопка «Настройки» в боковой панели → переключатель панели → папка → «Хуки» → модель → меню настроек. Карточка: текст аргументов → «Разрешить» → «Отклонить» → поле ввода; при появлении карточки фокус на неё не переходит, до «Разрешить» из поля — два Shift+Tab. Кнопка микрофона при занятом агенте в обходе пропущена. | Настройки: щёлкнуть «Режим и промпт», Tab; снова щёлкнуть и Shift+Tab пять раз. Чат: при карточке щёлкнуть поле, Shift+Tab три раза. | меню: [1](../../ux-workflow/desktop-ux/screens/w0/14-tab-menu-1.png), [2](../../ux-workflow/desktop-ux/screens/w0/14-tab-menu-2.png), [3](../../ux-workflow/desktop-ux/screens/w0/14-tab-menu-3.png), [4](../../ux-workflow/desktop-ux/screens/w0/14-tab-menu-4.png), [6](../../ux-workflow/desktop-ux/screens/w0/14-tab-menu-6.png); шапка (обратный обход): [модель](../../ux-workflow/desktop-ux/screens/w0/15-tab-header-1.png), [хуки](../../ux-workflow/desktop-ux/screens/w0/15-tab-header-2.png), [папка](../../ux-workflow/desktop-ux/screens/w0/15-tab-header-3.png), [панель](../../ux-workflow/desktop-ux/screens/w0/15-tab-header-4.png), [настройки](../../ux-workflow/desktop-ux/screens/w0/15-tab-header-5.png); карточка: [появилась](../../ux-workflow/desktop-ux/screens/w0/13-chat10-approval.png), [поле](../../ux-workflow/desktop-ux/screens/w0/24-tab-approval-0.png), [Отклонить](../../ux-workflow/desktop-ux/screens/w0/24-tab-approval-1.png), [Разрешить](../../ux-workflow/desktop-ux/screens/w0/24-tab-approval-2.png), [аргументы](../../ux-workflow/desktop-ux/screens/w0/24-tab-approval-3.png) |
| 6 | `designer-10` | **Наблюдал.** При ширине клиентской части 1200 px боковая панель раскрыта, холсту остаётся ≈254 px из 1200 — один узел (220 px). При 1199 px панель сворачивается и холст растёт до ≈368 px. Ширины измерены по снимку. | Настройки → Агенты, граф с двумя узлами, задать ширину окна 1200, затем 1199. | [1200](../../ux-workflow/desktop-ux/screens/w0/25-designer10-1200.png), [1199](../../ux-workflow/desktop-ux/screens/w0/26-designer10-1199.png) |

### Не проверено

- Физическая клавиатура и мышь: все нажатия — сообщениями окну.
- Alt+Enter; Enter при ещё не загруженной среде и во время старта диктовки.
- Причина `chat-8` (классовый обработчик `TextBox.OnKeyDown` помечает Enter обработанным раньше `OnPromptKeyDown`) — объяснение, согласующееся с наблюдением; отладчиком не подтверждалась.
- `chat-1` при пустой истории.
- Esc при занятом агенте (прерывание задачи) и в поле задачи графа — кнопка «Запустить» была недоступна из-за ошибки графа.
- `shell-7` на экране 1366×768.
- Светлая тема.

### Замечено по пути (вне списка, не разбиралось)

- Набранный черновик переходит в новую сессию по «Новая сессия».
- После прерывания этапа сообщение пользователя показано в ленте дважды ([снимок](../../ux-workflow/desktop-ux/screens/w0/08-chat1-single-up.png)).
- При 1200 px строка состояния внизу обрезается справа ([снимок](../../ux-workflow/desktop-ux/screens/w0/25-designer10-1200.png)).
