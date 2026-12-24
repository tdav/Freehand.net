# Дизайнер агентов — план реализации

> **Исполнение:** дочерние сессии Claude Code в отдельных worktree, по волнам; координатор принимает и сливает.
> Внутри сессии — superpowers:subagent-driven-development или executing-plans по своим задачам. Шаги — чек-боксы `- [ ]`.

**Цель:** раздел настроек «Агенты» — визуальный дизайнер на свободном графе, где узел — агент с промптом, скиллами и разрешениями, а связи исполняет Microsoft Agent Framework Workflows.

**Архитектура:** чистая модель (агент, граф, проверка схемы, доверие) — в `Freehand.Core/Designer`, без зависимостей от Agent Framework. Исполнение графа и запуск агента узла — в `Freehand.Host/Designer` поверх `Microsoft.Agents.AI.Workflows` и harness. Холст — `NodeEditorAvalonia` в `Freehand.Agents.Avalonia`. Волны 2а/2б/2в зависят только от контракта волны 1 и идут параллельно.

**Стек:** .NET 10, C#, Avalonia 12.2.1, CommunityToolkit.Mvvm, Microsoft.Agents.AI 1.29.0 (`.Workflows`, `.Harness`, `.Hyperlight`), NodeEditorAvalonia 12.2.0, xUnit-проекты `tests/Freehand.Tests` и `tests/Freehand.Avalonia.Tests`.

**Спецификация:** `docs/superpowers/specs/2026-12-24-agent-designer-design.md` — исполнитель читает её целиком до начала.

**Журнал:** `docs/superpowers/plans/2026-12-24-agent-designer-ledger.md` — каждая сессия дописывает в свой раздел выводы, меняющие чужие задачи (уточнённые сигнатуры, найденные ограничения). Читать журнал перед началом обязательно.

## Поправки после волн 0 и 1 (читать до своего раздела; при расхождении с текстом ниже правы поправки и журнал)

Волна 1 слита в master. Её контракт — в коде `src/Freehand.Core/Designer/` и в журнале, раздел «Волна 1»; факты движка и песочницы — в журнале, раздел «Волна 0». Оба раздела обязательны к прочтению.

1. **`Save` в обоих хранилищах** — `Save(x, string workingDirectory, string freehandHome)`, корень выбирает `IsProject`; возвращает запись, перечитанную с диска. Переименование — `Save` нового + `Delete` старого + правка узлов графов (делает интерфейс).
2. **Файл с ошибкой прав не даёт** и не перезаписывается; его содержимое интерфейс показывает чтением файла. Имя в файле обязано совпадать с именем папки/файла. Код `graph-file-error` добавлен; `unreachable` всегда приходит вместе с `cycle-without-limit`.
3. **Движок графа (волна 2а)** — по журналу, раздел «Волна 0»: запуск `InProcessExecution.OffThread.RunStreamingAsync` + `run.WatchStreamAsync(ct)` (токен обязательно во `WatchStreamAsync`, токен в `RunStreamingAsync` исполнителей не отменяет); адресная отправка требует ребра `AddEdge`, неизвестный `targetId` и `YieldOutputAsync` без `WithOutputFrom` — молчаливая потеря; у останова нет события — свой флаг; ошибку узла ловить внутри узла (из `OnMessageDeliveryFinishedAsync` она приходит без id узла); встроенного предела шагов нет; перед `RunFinished` дождаться `DisposeAsync`. Порядок определения статуса — как в рекомендации журнала. Общее состояние запуска защищать `lock`: получатели одного шага идут одновременно. Обязательные тесты сверх списка 2а: `AllTargetsHaveEdges_AllNodesInOutput` ⚑ (для графа из спецификации у каждой связи есть ребро и каждый узел объявлен источником итога) и `Cancel_WhileNodeIgnoresToken_FinishesCancelledAfterNodeEnds`.
4. **Песочница (волна 2б)**: гостю виден только один каталог `HostInputDirectory` → `/input`, всегда только для чтения; `FileMounts` не работают; записи из песочницы на диск хоста нет. Поэтому: `sandbox` получает `HostInputDirectory` = единственная папка из `agent.Folders` либо рабочая папка; новое правило схемы `sandbox-one-folder` — «Код в песочнице» и больше одной папки (волна 2б добавляет его в `GraphValidator.cs` и `GraphValidatorTests.cs` — единственная разрешённая ей правка файлов волны 1); `SandboxNeedsFileWrite` всегда `false`. Python-гость в проекте несовместим (`Guest.Python 0.8.0` против `Api 0.10.0`): волна 2б поднимает версию гостя до `0.10.0` в `Directory.Packages.props` (одна строка) и добавляет тест, который реально исполняет код в песочнице. `AllowedDomains` запуском не проверялись — проверить в 2б.4 или прямо написать «не проверено».
5. **Файлы (волна 2б)**: `FileSystemAgentFileStore` запечатан — обёртка композицией над `AgentFileStore`; корневые `ls`/`grep` приходят с путём `''` — пропускать и фильтровать результат до разрешённых папок и их предков; текст отказа модели даёт промежуточный слой вызова функций (образец в журнале).
6. **Одобрение (волны 2б, 3)**: `ToolApprovalRequestContent` приходит в стриме, поток кончается, ответ `CreateResponse(...)` отправляется следующим запуском того же агента с той же сессией (цикл-образец в журнале). Проверить на `FreehandHarnessAgent` с хуками — на нём не проверялось.
7. **Доверие (волна 3)**: спрашивать при `graph.IsProject` **или** если хотя бы в одном узле стоит проектный агент. В отпечаток добавить содержимое проектных скиллов, названных в `skills` агентов графа: новая перегрузка `GraphTrust.Fingerprint(graph, agents, IReadOnlyList<SkillDefinition> skills)` в `GraphTrust.cs` + тест `Fingerprint_ChangesWhenProjectSkillChanges` ⚑ (волне 3 разрешена эта правка файла волны 1).
8. **`Directory.Packages.props`** правят две сессии: 2б — одну строку версии `Guest.Python`, 2в — добавляет строки `NodeEditorAvalonia*`. Других строк не трогать.
9. **Модель сессий**: волны 2а, 2б, 3 — Opus (`claude-opus-5-6`), 2в — Sonnet.

10. **Перед волной 3** обязателен раздел журнала «Ревью стыков волны 2»: риски Р1, Р4–Р7 и пункты 1–12 «Что нужно знать волне 3» входят в задачу волны 3 наравне с её разделом плана. Волне 3 разрешено добавить в `GraphValidator.cs` правила `bad-site` и `folder-outside` с тестами. Доработки Р2, Р3, Р8 и размер узлов на холсте делает сессия 2в, запрет записи в `.freehand/` — сессия 2б; их файлы волна 3 не правит.

## Общие ограничения

- Правила проекта — `CLAUDE.md` (разделы «Правила кода» и «Дочерняя сессия»): предупреждения — ошибки; комментарии и коммиты на русском; приватные поля без `_`, через `this.`; без лишних private-помощников, интерфейсов с одной реализацией и фабрик одного продукта.
- Не менять и не ослаблять: `src/Freehand.Host/Workflows/**`, `src/Freehand.Core/Workflows/**`, `RoleCatalog`, `HarnessRoleRunner`, режим `IsolatedRole` в `FreehandHarnessAgent` и существующие тесты. Новое поведение — новыми членами и новыми файлами.
- Сведения о пакетах — из XML-документации в `~/.nuget/packages/<pkg>/<ver>/`, рефлексии или исходников пакета, не по памяти. У `NodeEditorAvalonia` XML-документации нет: образец — код пробы в ветке `x-/spike-node-editor-c8a3cb` (`src/Freehand.Agents.Avalonia/Views/SpikeNodeGraph.cs`, `SpikeNodeEditorView.axaml`), читать через `git show x-/spike-node-editor-c8a3cb:<путь>`.
- Пакет `NodeEditorAvalonia.Mvvm` не подключать (тянет ReactiveUI).
- Каждая сессия правит только файлы из своего списка. Нужна правка чужого файла — написать координатору, не править.
- `git add` и `git commit -m "…" -- <точные пути файлов>`; папки и `-A` запрещены. Сборка в свой каталог при блокировке вывода (`-o`, прямые слеши), после сборки — `git status`.
- Сигнатуры в блоках «Контракт» обязательны дословно: на них опираются соседние сессии. Тела — на усмотрение исполнителя. **Примеры кода в плане не прогонялись — это наброски; при расхождении с компилятором прав компилятор, расхождение записать в журнал.**
- Тесты: модель — подставной `IChatClient`, без сети и ключей. Каждый тест на исполнение графа — со страховочным таймаутом 10 с (зависание должно падать, а не вешать прогон).
- **Доказательство мутацией.** Для тестов, помеченных ⚑: временно сломать проверяемое условие, убедиться, что тест краснеет, вернуть, подтвердить пустой `git diff`. Результат — в отчёт.
- Готовность сессии: `dotnet build Freehand.slnx` без предупреждений, полный `dotnet test Freehand.slnx` (в фоне, дождаться), коммиты в своей ветке, отчёт по образцу из `CLAUDE.md`.

## Как выглядит молчаливый отказ (назвать и проверить)

| Выглядит нормально | На самом деле | Кто проверяет |
|---|---|---|
| `AGENT.md` прочитан | неизвестный ключ или опечатка в `tools` молча проглочены, агент получил меньше/больше прав | волна 1 |
| Условие связи собрано | пустой текст условия → `Contains("")` всегда истинно | волна 1, 2а |
| Граф «отработал» | сообщение на несуществующий `targetId` молча пропало, итога нет | волна 2а |
| Узел ждёт входы | один источник не сработал — запуск тихо кончился без сообщения | волна 2а |
| Отмена проведена токеном | движок при отмене завершился без исключения, статус «успех» | волна 2а |
| Инструмент не выдан | но правило автоодобрения всё равно его одобряет, или он пришёл через другой набор | волна 2б |
| Список папок задан | путь с `..`, абсолютный путь или ссылка выводят за список | волна 2б |
| Согласие доверия сохранено | хеш считается не по тем файлам — изменённый агент запускается без вопроса | волна 1, 3 |

## Review Focus

1. Файлы `AGENT.md` и граф, испорченные правкой руками (битый YAML/JSON, пустой файл, неизвестный ключ) — раздел открывается, файл показан с ошибкой, остальные работают. Тест — волна 1 (`Parse_*`, `Load_*`), волна 2в (снимок списка с ошибочным файлом).
2. Агент удалён или переименован, пока граф с ним открыт или запускается — ошибка схемы «агента нет», запуск не стартует; уже идущий запуск называет узел. Тест — волна 1 (`Validate_MissingAgent`), волна 2а.
3. Отмена и ошибка модели посреди запуска (в том числе в параллельной ветке и во время ожидания одобрения) — запуск кончается статусом «отменён»/«ошибка узла X», ничего не висит. Тест — волна 2а ⚑, волна 3.
4. Очень длинный отчёт узла — на вход следующему идёт не больше `Coordinator.SubagentResultMaxChars` символов с пометкой об усечении; контекст следующего узла не переполняется. Тест — волна 2а.
5. Имена: кириллица, пробелы, заглавные, совпадение с командой чата или скиллом, два узла одного агента — имя приводится или отклоняется с текстом; id узлов различаются. Тест — волна 1, волна 2а (`TwoNodesSameAgent`).

---

## Волна 0 — пробы фактов (Sonnet, параллельно с волной 1)

Выбрасываемая ветка; в master не идёт. Результат — раздел «Волна 0» в журнале (файл журнала сессия передаёт координатору текстом отчёта; координатор коммитит его в master).

- [ ] **0.1** Получатели одного шага графа: два исполнителя получают сообщение от одного источника; каждый ждёт 300 мс и пишет время начала/конца. Ответ: одновременно или по очереди; как это включается (`InProcessExecution.*`).
- [ ] **0.2** Адресная отправка: `IWorkflowContext.SendMessageAsync(message, targetId)` — нужно ли ребро `AddEdge` между узлами, что происходит при неизвестном `targetId` (исключение или тишина), как исполнитель получает итог (`YieldOutputAsync`) и останов (`RequestHaltAsync`) — что видит вызывающий в потоке событий. `OnMessageDeliveryFinishedAsync`: вызывается ли раз на шаг после всех доставок.
- [ ] **0.3** Цикл A→B→A из двух исполнителей с счётчиком: работает ли без особых настроек, есть ли встроенный предел шагов.
- [ ] **0.4** Отмена: отменить токен посреди работы исполнителя — чем кончается поток событий (исключение, событие, тишина).
- [ ] **0.5** Hyperlight: `FileMount` — можно ли писать в смонтированную папку, есть ли режим «только чтение»; видит ли гость что-то кроме монтирований; работают ли две песочницы одновременно. Если Hyperlight на машине не запускается — так и записать, с текстом ошибки.
- [ ] **0.6** Harness: точные имена `FileAccessProviderOptions.DisableWriteTools`, типа файлового хранилища (`AgentFileStore` / `FileSystemAgentFileStore`) и его виртуальных членов — можно ли обернуть, чтобы отказывать вне списка папок; как запрос одобрения (`InputRequestContent` / `ToolApprovalRequestContent`) выглядит в стриме второго, не основного агента и как на него ответить.

Готово, когда по каждому пункту есть ответ «да/нет/как», минимальный код-образец, который реально запускался, и список непроверенного.

---

## Волна 1 — модель и проверка схемы (Opus)

**Файлы (создать):** `src/Freehand.Core/Designer/AgentDefinition.cs`, `AgentStore.cs`, `WorkflowGraph.cs`, `WorkflowGraphStore.cs`, `GraphValidator.cs`, `GraphTrust.cs`, `Templates/{researcher,coder,tester,reviewer}/AGENT.md` (встроенные ресурсы); `tests/Freehand.Tests/Designer/AgentStoreTests.cs`, `WorkflowGraphStoreTests.cs`, `GraphValidatorTests.cs`, `GraphTrustTests.cs`.
**Файлы (изменить):** `src/Freehand.Core/Freehand.Core.csproj` (только строка `EmbeddedResource` для шаблонов).

**Контракт** (пространство имён `Freehand.Core.Designer`):

```csharp
public enum AgentApproval { Ask, Auto }

public sealed record AgentDefinition(
    string Name, string Description, string Prompt,
    IReadOnlyList<string> Skills, string? Model,
    IReadOnlyList<string> Tools, AgentApproval Approval,
    IReadOnlyList<string> Folders, IReadOnlyList<string> Sites,
    string? FilePath = null, bool IsProject = false, string? Error = null);

public static class AgentTools   // значения ключа tools
{
    public const string FileRead = "file-read", FileWrite = "file-write", Shell = "shell",
        Sandbox = "sandbox", WebSearch = "web-search", McpPrefix = "mcp:";
}

public static class AgentStore
{
    public static string ProjectRoot(string workingDirectory);   // <wd>/.freehand/agents
    public static string HomeRoot(string freehandHome);          // <home>/agents
    public static IReadOnlyList<AgentDefinition> Discover(string workingDirectory, string freehandHome);
    public static AgentDefinition Parse(string text, string? filePath = null, bool isProject = false);
    public static string Format(AgentDefinition agent);
    public static AgentDefinition Save(AgentDefinition agent, string workingDirectory, string freehandHome); // корень по IsProject
    public static void Delete(AgentDefinition agent, string workingDirectory, string freehandHome);
    public static string NormalizeName(string raw);              // как SkillRegistry: [a-z0-9-]
    public static IReadOnlyList<AgentDefinition> Templates { get; }
}

public enum EdgeConditionKind { Contains, NotContains }
public sealed record EdgeCondition(EdgeConditionKind Kind, string Text);
public sealed record GraphNode(string Id, string Agent, double X, double Y);
public sealed record GraphEdge(string From, string To, EdgeCondition? Condition = null, int? MaxRepeats = null);
public sealed record WorkflowGraph(string Name, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges,
    string? FilePath = null, bool IsProject = false, string? Error = null);

public static class WorkflowGraphStore
{
    public static string ProjectRoot(string workingDirectory);   // <wd>/.freehand/workflows
    public static string HomeRoot(string freehandHome);          // <home>/workflows
    public static IReadOnlyList<WorkflowGraph> Discover(string workingDirectory, string freehandHome);
    public static WorkflowGraph Parse(string json, string? filePath = null, bool isProject = false);
    public static string Format(WorkflowGraph graph);
    public static WorkflowGraph Save(WorkflowGraph graph, string workingDirectory, string freehandHome); // корень по IsProject
    public static void Delete(WorkflowGraph graph, string workingDirectory, string freehandHome);
}

public sealed record GraphValidationContext(bool HyperlightEnabled, IReadOnlySet<string> ReservedNames,
    bool SandboxNeedsFileWrite = false);
public sealed record GraphIssue(string Code, string Message, string? NodeId = null, int? EdgeIndex = null);

public static class GraphValidator
{
    public const int DefaultMaxRepeats = 3;
    public static IReadOnlyList<GraphIssue> Validate(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, GraphValidationContext context);
    public static string? StartNodeId(WorkflowGraph graph);       // единственный узел без входящих связей, не считая связей с MaxRepeats
    public static string PermissionSummary(AgentDefinition agent); // строка для карточки узла
}

public static class GraphTrust
{
    public static string Fingerprint(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents); // по содержимому графа и его проектных агентов
    public static bool IsTrusted(string freehandHome, string fingerprint);
    public static void Trust(string freehandHome, string fingerprint);
}
```

Коды `GraphIssue.Code` (точные строки, на них опирается интерфейс): `no-nodes`, `start-count`, `unreachable`, `cycle-without-limit`, `missing-agent`, `self-edge`, `duplicate-edge`, `reserved-name`, `bad-name`, `empty-condition`, `bad-max-repeats`, `shell-with-folders`, `shell-with-sites`, `sites-with-web-search`, `sites-with-mcp`, `folders-with-mcp`, `sandbox-disabled`, `sandbox-needs-write`, `unknown-tool`, `agent-file-error`. Сообщения — русские, говорят, что исправить.

Решения, которые нельзя вывести из сигнатур:

- `Parse` агента и графа не бросает на испорченном содержимом: возвращает запись с заполненным `Error` и именем из пути. Неизвестный ключ заголовка или неизвестное значение `tools` — это `Error`/`unknown-tool`, а не молчаливый пропуск.
- `Format(Parse(x))` сохраняет все поля; порядок ключей — как в примере спецификации.
- Проектный агент перекрывает одноимённый общий. Ссылки вместо папок `.freehand`, `.freehand/agents`, `.freehand/workflows` в проекте не читаются и не пишутся (образец — `SkillRegistry.GetRemovalTarget` в `src/Freehand.Core/Skills.cs`); `Delete` удаляет только внутри своих корней.
- `sandbox-needs-write` выдаётся только при `SandboxNeedsFileWrite = true` (значение придёт из волны 0, пункт 0.5).
- `shell` без `file-write` — не ошибка; `PermissionSummary` для такого агента — «полный доступ (оболочка)».

**Задачи**

- [ ] **1.1 Агент: разбор, запись, обнаружение.** Тесты `AgentStoreTests`: `Parse_ReadsAllFields` (пример из спецификации → каждое поле), `Format_RoundTrips`, `Parse_UnknownKey_SetsError` ⚑, `Parse_UnknownTool_SetsError` ⚑, `Parse_EmptyFile_SetsError`, `Discover_ProjectOverridesHome`, `Discover_SkipsLinkedProjectFolder` ⚑ (junction на Windows), `NormalizeName_Cyrillic_Spaces_Upper` (`"Мой Ревьюер 2"` → непустое имя из `[a-z0-9-]` либо пустая строка — тогда `bad-name`), `Delete_RefusesOutsideRoots` ⚑, `Templates_HasFourValidAgents` (имена ровно `researcher, coder, tester, reviewer`, у каждого непустой промпт и `Error is null`). Коммит.
- [ ] **1.2 Граф: разбор, запись.** `WorkflowGraphStoreTests`: `Parse_SpecExample` (3 узла, 3 связи, у третьей `NotContains "APPROVED"`, `MaxRepeats == 3`), `Format_RoundTrips`, `Parse_BrokenJson_SetsError`, `Parse_UnknownConditionKind_SetsError` ⚑, `Discover_SkipsLinkedProjectFolder`. Коммит.
- [ ] **1.3 Проверка схемы.** `GraphValidatorTests` — по одному тесту на каждый код из списка выше (граф, в котором ровно эта ошибка, → ровно один `GraphIssue` с этим кодом и нужным `NodeId`/`EdgeIndex`) плюс `Validate_SpecExample_NoIssues`, `Validate_UnconditionalReturnWithLimit_Ok`, `Validate_TwoNodesSameAgent_Ok`, `Validate_EmptyConditionText` ⚑, `StartNodeId_IgnoresReturnEdges`, `PermissionSummary_*` (три строки из спецификации дословно). Мутация ⚑ также для `cycle-without-limit` и `shell-with-folders`. Коммит.
- [ ] **1.4 Доверие.** `GraphTrustTests`: `Fingerprint_ChangesWhenAgentPromptChanges` ⚑, `Fingerprint_ChangesWhenPermissionsChange` ⚑, `Fingerprint_IgnoresNodeCoordinates`, `Fingerprint_IgnoresHomeAgents`, `Trust_Persists`. Коммит.
- [ ] **1.5** Полная сборка и тесты, запись в журнал раздела «Волна 1»: всё, что разошлось с контрактом выше, с новой сигнатурой.

---

## Волна 2а — исполнение графа (Opus; после волн 0 и 1)

**Файлы (создать):** `src/Freehand.Host/Designer/GraphRunner.cs`, `GraphRunEvent.cs`; `tests/Freehand.Tests/Designer/GraphRunnerTests.cs`.

**Контракт** (пространство имён `Freehand.Agents.Host`, как у соседних файлов `Freehand.Host`):

```csharp
public abstract record GraphRunEvent(string? NodeId);
public sealed record NodeStarted(string NodeId, string Agent, int Attempt) : GraphRunEvent(NodeId);
public sealed record NodeCompleted(string NodeId, string Report) : GraphRunEvent(NodeId);
public sealed record EdgeFired(string From, string To, int? RepeatsLeft) : GraphRunEvent(From);
public sealed record RunFinished(GraphRunStatus Status, string Message, IReadOnlyList<(string NodeId, string Report)> Results) : GraphRunEvent((string?)null);
public enum GraphRunStatus { Completed, RepeatLimit, NodeFailed, Starved, Cancelled }

/// <summary>Запускает агента узла и возвращает его отчёт. Реализацию даёт волна 2б.</summary>
public delegate Task<string> NodeInvoker(GraphNode node, AgentDefinition agent, string input, CancellationToken ct);

public sealed class GraphRunner(NodeInvoker invoke, int reportMaxChars)
{
    public IAsyncEnumerable<GraphRunEvent> RunAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task, CancellationToken ct);
}
```

Решения:

- Перед запуском — `GraphValidator.Validate`; при ошибках — один `RunFinished(NodeFailed, …)` без запуска узлов (контекст проверки передаёт вызывающий через перегрузку или параметр — на усмотрение, записать в журнал).
- Исполнитель узла, адресная отправка, своё ожидание входов и останов — по фактам из журнала, раздел «Волна 0» (пункты 0.1–0.4). Встроенные условные рёбра и `AddFanInBarrierEdge` не использовать (причины — в спецификации, раздел «Исполнение»).
- Поток событий всегда заканчивается ровно одним `RunFinished`. Ни одного пути, который просто возвращает управление: в отчёте — таблица всех путей завершения исполнителя узла (нет исходящих; ни одна не сработала; предел повторов; исключение агента; отмена; недождавшийся вход) и что по каждому получает вызывающий.
- Вход узла собирается строкой: задача, затем отчёты прямых предшественников с заголовком-именем отправителя, затем при `Attempt > 1` собственный прошлый отчёт. Каждый отчёт усечён до `reportMaxChars` с пометкой «[усечено]».
- `Starved`: граф затих, а у узла есть полученные, но не все безусловные входы — `Message` = «узел X не дождался отчёта от Y».

**Задачи** (подставной `NodeInvoker` — словарь «id узла → функция от входа»; у каждого теста таймаут 10 с)

- [ ] **2а.1 Цепочка и итог.** `Linear_PassesReports` (A→B→C: вход B содержит отчёт A и текст задачи; `Results` — один элемент, узел C), `SingleNode_ReportIsResult`, `LongReport_TruncatedForNextNode` (отчёт 50 000 символов, `reportMaxChars = 1000` → вход следующего ≤ ~1 200 и содержит «[усечено]»), `InvalidGraph_FinishesWithoutRunningNodes`. Коммит.
- [ ] **2а.2 Условия.** `Contains_FiresCaseInsensitive`, `NotContains_SkipsWhenPresent`, `NoEdgeFired_ReportIsResult`, `ConditionOperandsNotSwapped` ⚑ (условие `Contains "OK"`, отчёт «ok done» → связь сработала; отчёт «fail» → нет). Коммит.
- [ ] **2а.3 Разветвление и сбор.** `FanOut_BothRecipientsRun`, `Join_WaitsForAllUnconditionalInputs` ⚑ (узел D с входами B и C запускается один раз, вход содержит оба отчёта с именами), `Join_Starved_WhenSourceSkipped` ⚑ (`Status == Starved`, сообщение называет оба узла), `TwoNodesSameAgent_RunSeparately`. Коммит.
- [ ] **2а.4 Возврат.** `Loop_StopsWhenConditionClears` (ревьюер на второй попытке отвечает APPROVED → `Completed`, у coder `Attempt` 1 и 2), `Loop_RepeatLimit` ⚑ (`MaxRepeats = 3`: ровно 3 прохода по связи, затем `RepeatLimit`, сообщение называет связь и число 3), `Loop_SecondAttemptSeesOwnPreviousReport`, `EdgeFired_RepeatsLeft_CountsDown` (2, 1, 0). Коммит.
- [ ] **2а.5 Ошибка и отмена.** `NodeThrows_RunFinishedNodeFailed` ⚑ (сообщение называет узел), `Cancel_MidNode_FinishesCancelled` ⚑ (не исключение наружу и не тишина — `RunFinished(Cancelled)`), `Cancel_ParallelBranch`. Коммит.
- [ ] **2а.6** Полная сборка и тесты; таблица путей завершения и расхождения с контрактом — в журнал, раздел «Волна 2а».

---

## Волна 2б — агент узла и разрешения (Opus; после волн 0 и 1, параллельно с 2а и 2в)

**Файлы (создать):** `src/Freehand.Host/Designer/NodeAgentRunner.cs`, `src/Freehand.Agents/FolderLimitedFileStore.cs` (если волна 0 подтвердила обёртку хранилища; иначе способ — по журналу), `tests/Freehand.Tests/Designer/NodeAgentRunnerTests.cs`, `FolderLimitedFileStoreTests.cs`.
**Файлы (изменить):** `src/Freehand.Agents/FreehandHarnessAgent.cs` — только новые необязательные свойства в параметрах и их учёт; поведение при значениях по умолчанию и режим `IsolatedRole` не меняются.

**Контракт:**

```csharp
/// <summary>Запрос одобрения действия узла; true — выполнить.</summary>
public delegate Task<bool> NodeApprovalHandler(string nodeId, string agent, string toolName, string argumentsPreview, CancellationToken ct);

public sealed class NodeAgentRunner : IDisposable
{
    // Конструктор — на усмотрение исполнителя; обязан принимать всё нужное явными параметрами
    // (настройки, рабочую папку, домашнюю папку, реестр скиллов, каталог MCP-инструментов,
    // фабрику IChatClient по модели, общий AgentCoordinator, NodeApprovalHandler) и не зависеть от FreehandRuntime.
    // Точную сигнатуру записать в журнал — её вызывает волна 3.
    public Task<string> InvokeAsync(GraphNode node, AgentDefinition agent, string input, CancellationToken ct); // совместим с NodeInvoker
    public IReadOnlyList<string> ToolNamesFor(AgentDefinition agent); // что реально получит агент — для тестов и диалога доверия
}
```

Решения:

- Набор инструментов строится только из `agent.Tools`: `file-read` → файловые инструменты чтения; `file-write` → плюс запись (иначе `DisableWriteTools`); `shell` → инструмент оболочки на `Freehand.Core/Shell.cs` (имя инструмента — как у ядра: `bash` или `pwsh`); `sandbox` → `execute_code` Hyperlight с монтированием только `agent.Folders` (пусто — рабочая папка) и `AllowedDomains = agent.Sites`; `web-search` → поиск провайдера; `mcp:<сервер>` → инструменты только этого сервера. Инструменты скиллов — ограниченный вариант: каталог и загрузка только `agent.Skills`. `delegate_task`, память, todo, режим агента узлу не выдаются.
- `Approval.Auto` — автоодобрение ровно выданных имён; `Approval.Ask` — каждое действие, кроме чтения файлов, идёт в `NodeApprovalHandler`; отказ возвращается модели как отказ инструмента, узел продолжает работу.
- Папки: путь нормализуется (`Path.GetFullPath` относительно рабочей папки); вне списка, через `..`, абсолютный вне списка, через ссылку — отказ с текстом, без исключения наружу.
- Системный промпт узла = `agent.Prompt` + каталог его скиллов. Модель — `agent.Model` или модель чата.
- Перед запуском — повторная проверка разрешений агента теми же правилами, что `GraphValidator` (вызвать его на графе из одного узла или вынести общую проверку — записать в журнал): запуск агента с неисполнимым сочетанием бросает `InvalidOperationException` с текстом правила. Интерфейс — не единственная защита.

**Задачи**

- [ ] **2б.1 Набор инструментов.** `ToolNamesFor_OnlyRequested` ⚑ (агент `[file-read]` → нет записи, оболочки, песочницы, поиска, MCP, `delegate_task`), `ToolNamesFor_Shell_AddsShellTool`, `ToolNamesFor_Mcp_OnlyThatServer` ⚑, `ToolNamesFor_Skills_OnlyListed` ⚑ (загрузка неотмеченного скилла возвращает отказ), `Invoke_UnsatisfiablePermissions_Throws` ⚑. Коммит.
- [ ] **2б.2 Папки.** `FolderLimitedFileStoreTests`: `Read_InsideFolder_Ok`, `Read_Outside_Refused` ⚑, `Read_DotDotEscape_Refused` ⚑, `Read_AbsoluteOutside_Refused`, `Read_ThroughLink_Refused` (junction), `Write_Outside_Refused`, `EmptyFolders_WholeWorkingDirectory`. Коммит.
- [ ] **2б.3 Запуск и одобрение** (подставной `IChatClient`, который просит вызвать инструмент, затем отвечает текстом). `Invoke_ReturnsFinalText`, `Invoke_Ask_CallsApprovalHandler` ⚑ (имя узла, агента и инструмента верные), `Invoke_Ask_Denied_ToolNotExecuted` ⚑ (файл не создан), `Invoke_Auto_NoHandlerCall`, `Invoke_ToolNotGranted_NotExecuted` ⚑ (модель просит невыданный инструмент — не исполняется), `Invoke_UsesAgentModel`, `Invoke_Cancel_Throws OperationCanceledException`. Коммит.
- [ ] **2б.4 Песочница.** Если волна 0 показала, что Hyperlight на машине работает: тест монтирования только `agent.Folders` и списка доменов. Если нет — проверка того, какие параметры переданы провайдеру (тест формы; в комментарии к тесту написать, чего он не ловит), и строка «песочница исполнением не проверена» в отчёте. Коммит.
- [ ] **2б.5** Регрессия: существующие `HarnessRoleRunnerTests` и тесты harness зелёные без правок. Полная сборка и тесты; точная сигнатура конструктора `NodeAgentRunner` и расхождения — в журнал, раздел «Волна 2б».

---

## Волна 2в — холст дизайнера (Sonnet; после волны 1, параллельно с 2а и 2б)

**Файлы (создать):** `src/Freehand.Agents.Avalonia/Views/AgentsView.axaml(.cs)`, `ViewModels/AgentsViewModel.cs`, `ViewModels/AgentGraphModels.cs` (реализации интерфейсов `NodeEditorAvalonia.Model`); в `tests/Freehand.Avalonia.Tests/` — `AgentsViewTests.cs`.
**Файлы (изменить):** `Directory.Packages.props`, `src/Freehand.Agents.Avalonia/Freehand.Agents.Avalonia.csproj` (пакеты `NodeEditorAvalonia`, `NodeEditorAvalonia.Model` 12.2.0); `Models/DrawerNavigationItem.cs` (значение `Agents` после `Skills`), `Models/Icons.cs` (значок), `ViewModels/MainWindowViewModel.cs` (пункт меню после «Скиллы», создание `AgentsViewModel`, `AttachRuntime`), `Views/MainWindow.axaml` (подключение вида по образцу `SkillsView`).

**Контракт (для волны 3):**

```csharp
public sealed class AgentsViewModel : ObservableObject
{
    public void AttachRuntime(FreehandRuntime runtime);
    /// <summary>Запрос запуска графа: (граф, агенты на момент запуска, текст задачи).</summary>
    public event Action<WorkflowGraph, IReadOnlyList<AgentDefinition>, string>? GraphRunRequested;
    public void Refresh();   // перечитать агентов и графы с диска
}
```

Решения:

- Макет, состояния и тексты — раздел «Как это выглядит» спецификации. Стили — ресурсы `Swiss.*`; оформление узлов и стрелок взять из пробы (`SpikeNodeEditorView.axaml`).
- Данные — только через `AgentStore`, `WorkflowGraphStore`, `GraphValidator` из волны 1. `GraphValidationContext`: `HyperlightEnabled` из настроек runtime; `ReservedNames` — имена скиллов (`runtime.Skills.Skills`) и встроенных команд чата (собрать по `ChatViewModel`, список — в журнал).
- Ошибки схемы: счётчик «⚠ N» у кнопок, список с текстами, подсветка узла/связи по `NodeId`/`EdgeIndex`; «Запустить» неактивна при любой ошибке и при несохранённых изменениях.
- Связь с `MaxRepeats` рисуется дугой снизу (как в пробе), подпись — «содержит: X · до N повторов» / «не содержит: X · до N» / «до N повторов».
- «Запустить» спрашивает текст задачи в строке под холстом (не отдельным окном) и поднимает `GraphRunRequested`. Сам запуск — волна 3.
- Удаление узла/связи — клавиша `Delete` и кнопка в карточке; удаление агента с диска — с подтверждением в карточке по образцу «Удалить скилл» (`SkillsView.axaml`): «Отмена» слева, «Удалить» крайняя справа. Агент, стоящий в графах, при удалении называет эти графы.
- Файл с `Error` показывается в списке с пометкой и текстом ошибки, не открывается на холсте и не роняет раздел.

**Задачи** (тесты — `Avalonia.Headless`, по образцу `tests/Freehand.Avalonia.Tests/AvaloniaHostTests.cs`; снимки — в `.claude/process/renders/` своего worktree)

- [ ] **2в.1 Пакеты, пункт меню, пустое состояние.** `AgentsSection_OpensFromMenu`, `EmptyState_ShowsTemplatesButton`, `CreateFromTemplate_WritesFourAgents` (на диске 4 `AGENT.md`). Снимок пустого состояния, светлая и тёмная. Коммит.
- [ ] **2в.2 Список и карточка агента.** `EditAgent_SavesToDisk` (изменить промпт и `tools` → `AgentStore.Discover` возвращает новое), `PermissionCheckboxes_MapToTools` ⚑ (каждая галочка ↔ своё значение `AgentTools`; снять «Запись файлов» → в файле нет `file-write`), `BrokenAgentFile_ShownWithError`, `DeleteAgent_ConfirmThenRemoves`. Снимок карточки с блоком «Разрешения». Коммит.
- [ ] **2в.3 Холст.** `LoadGraph_ShowsNodesAndEdges` (пример спецификации: 3 узла, 3 связи, подпись возврата дословно «не содержит: APPROVED · до 3 повторов»), `DragNode_ChangesCoordinatesAfterSave`, `ConnectNodes_AddsEdge`, `DeleteKey_RemovesSelectedEdge`, `SelectEdge_EditConditionAndRepeats`, `SaveLoad_RoundTrip` ⚑ (сохранить, перечитать с диска, сравнить узлы, связи, условия). Снимки: граф с возвратом, выбранный узел, выбранная связь. Коммит.
- [ ] **2в.4 Ошибки схемы и запуск.** `InvalidGraph_DisablesRun_ShowsIssues` ⚑ (цикл без предела → кнопка неактивна, текст ошибки виден; исправить → активна), `UnsatisfiablePermissions_ShownOnNode` (`shell` + папки), `Run_RaisesGraphRunRequested` (с введённым текстом задачи), `Run_DisabledWhenUnsaved`. Снимок схемы с ошибкой. Коммит.
- [ ] **2в.5** Полная сборка и тесты (UI-набор прогнать трижды: в пробе один тест из 40 однажды упал на «другой поток владеет объектом»; новое падение сравнить с прогоном на чистой базе). Список встроенных команд чата и расхождения — в журнал, раздел «Волна 2в».

---

## Волна 3 — запуск из приложения (Opus; после слияния 2а, 2б, 2в)

**Файлы (создать):** `src/Freehand.Host/Designer/GraphRunHost.cs` (сборка `NodeAgentRunner` + `GraphRunner` из runtime), `src/Freehand.Agents.Avalonia/Views/GraphTrustDialog.axaml(.cs)`, `src/Freehand.Agents.Avalonia/ViewModels/ChatViewModel.Graph.cs`; тесты `tests/Freehand.Tests/Designer/GraphRunHostTests.cs`, `tests/Freehand.Avalonia.Tests/GraphRunTests.cs`.
**Файлы (изменить):** `src/Freehand.Host/FreehandRuntime.cs` (один метод `RunGraphAsync` рядом с `TryBuildSkillPrompt`), `ViewModels/ChatViewModel.cs` (ветка команды `/<имя-графа>` в разборе команд по умолчанию и вызов частичного файла), `ViewModels/MainWindowViewModel.cs` (подписка на `GraphRunRequested`, переход в чат).

**Контракт:**

```csharp
// FreehandRuntime
public IAsyncEnumerable<GraphRunEvent> RunGraphAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents,
    string task, NodeApprovalHandler approve, CancellationToken ct);
```

Решения:

- Перед первым запуском проектного графа — `GraphTrustDialog` со списком узлов и `NodeAgentRunner.ToolNamesFor` для каждого; кнопки прижаты вправо: «Отмена», «Доверять и запустить». Отказ — запуск не начинается. Образец — `McpTrustDialog`.
- События в чате — по образцу `WorkflowView` / `ChatViewModel.Workflow.cs`: строка на `NodeStarted` («▶ coder · попытка 2»), отчёт узла сворачиваемым блоком, строка на `EdgeFired` («reviewer → coder · осталось повторов: 1»), итог `RunFinished` — обычным сообщением ассистента; статусы `RepeatLimit`, `NodeFailed`, `Starved`, `Cancelled` — с понятным русским текстом.
- Одобрение узла — тот же элемент чата, что у основного агента (`FreehandRuntime`, обработка одобрений, строки ~1835–1967; `ChatViewModel` ~700), с именем узла в заголовке.
- Остановка — существующая кнопка остановки хода; пока идёт запуск графа, новый ввод в чат ведёт себя как во время обычного хода агента.
- `/<имя-графа> <задача>`: графы перечитываются с диска в момент команды; неизвестное имя идёт прежним путём (скиллы), поведение существующих команд не меняется.

**Задачи**

- [ ] **3.1 Сборка запуска.** `GraphRunHostTests` (подставной `IChatClient`): `RunGraph_TwoNodes_EndToEnd` (события в порядке `NodeStarted, NodeCompleted, EdgeFired, NodeStarted, NodeCompleted, RunFinished(Completed)`), `RunGraph_NodeWithoutShell_CannotRunShell` ⚑ (сквозной: модель узла просит `bash`, агент без `shell` → команда не исполнена), `RunGraph_Approval_RoutedToHandler` ⚑, `RunGraph_Cancel_FinishesCancelled` ⚑. Коммит.
- [ ] **3.2 Чат.** `GraphRunTests` (headless): `RunFromDesigner_SwitchesToChat_ShowsProgress`, `SlashGraphName_RunsGraph`, `SlashUnknown_FallsBackToSkills` (регрессия), `ApprovalPrompt_ShowsNodeName`, `StopButton_CancelsRun`, `RepeatLimit_ShowsMessage`. Снимки: идущий запуск, запрос одобрения узла, итог. Коммит.
- [ ] **3.3 Доверие.** `ProjectGraph_FirstRun_ShowsTrustDialog`, `TrustDeclined_DoesNotRun` ⚑, `TrustedGraph_ChangedAgent_AsksAgain` ⚑, `HomeGraph_NoDialog`. Снимок диалога. Коммит.
- [ ] **3.4** Полная сборка и тесты; ручной прогон в живом приложении с локальной моделью из настроек, если она доступна (граф researcher→coder→reviewer с возвратом) — снимки или прямо «в живом приложении не проверено». Журнал, раздел «Волна 3».

---

## Приёмка и слияние (координатор)

- После каждой волны: коммиты и `git status` дерева, чтение диффа, логи, снимки; спорные находки проверить самому.
- Волны 2а/2б/2в сливаются вместе: перед слиянием — агент `merge-reviewer` (общий риск: контракты волны 1, `FreehandHarnessAgent`, `Directory.Packages.props`), затем слияние во временном дереве и полный `dotnet build` + `dotnet test` суммы.
- После волны 3 — финальное ревью ветки на Opus с названными рисками: путь, оставляющий запуск без `RunFinished`; инструмент, доступный узлу мимо `agent.Tools`; выход за список папок; запуск проектного графа без согласия.
- Дефект, найденный ревью, чинится в коде **и** в этом плане.
- Пуш в `origin` — только по слову пользователя. Затем архив сессий, удаление worktree и веток, включая пробу `x-/spike-node-editor-c8a3cb`.
