# Дизайнер агентов — журнал

План: `docs/superpowers/plans/2026-12-24-agent-designer.md`. Сюда пишутся выводы, которые меняют чужие задачи:
уточнённые сигнатуры, найденные ограничения, принятые правила. Каждая сессия правит только свой раздел.

## Волна 0 — пробы фактов

Ветка пробы `x-/designer-w0-facts-407362` (не сливать), код — `scratch/DesignerFacts/`.
Запуск: `dotnet run --project scratch/DesignerFacts -- graph|graph2|graph3|files|approval|hyperlight [js]|mounts`.
Всё ниже запускалось (net11.0, Workflows 1.29.0, Harness 1.29.0, Hyperlight 1.29.0-preview.261207.1), если не помечено «не проверено».

### 0.1 Одновременность получателей одного шага
**Да, но кооперативно (async), а не потоками.** `Default`, `OffThread`, `Lockstep`: два обработчика с `await Task.Delay(300)` начинаются оба в 0 мс и кончаются в ~309 мс.
С `Thread.Sleep(300)` (синхронный код) — по очереди, ~610 мс. Включать ничего не нужно.
`InProcessExecution.Concurrent` — это про параллельные *запуски* одного графа; с обычными экземплярами исполнителей падает:
`InvalidOperationException: Workflow must only consist of cross-run share-capable or factory-created executors`.
После `await` продолжения идут на пуле потоков — общее состояние запуска защищать `lock`.
Два узла, делающие работу в `OnMessageDeliveryFinishedAsync`, тоже идут одновременно (оба 0→309 мс).

```csharp
var a = new Node("a", async (m, c, ct) => await c.SendMessageAsync(new Msg("a", 1), ct));
var b = new Node("b", work); var d = new Node("c", work);   // work: await Task.Delay(300, ct)
var wf = new WorkflowBuilder(a).AddEdge(a, b).AddEdge(a, d).Build();
await using var run = await InProcessExecution.OffThread.RunStreamingAsync(wf, new Msg("start", 0));
await foreach (var e in run.WatchStreamAsync()) { }
```

### 0.2 Адресная отправка, итог, останов
Сигнатуры:
- `ValueTask IWorkflowContext.SendMessageAsync(object message, string? targetId, CancellationToken)`
- `ValueTask YieldOutputAsync(object, CancellationToken)`; `ValueTask RequestHaltAsync()`; `ValueTask AddEventAsync(WorkflowEvent, CancellationToken)`
- `Executor<TInput>(string id, …)`; переопределять `ValueTask HandleAsync(TInput, IWorkflowContext, CancellationToken)`,
  `ValueTask OnMessageDeliveryFinishedAsync(IWorkflowContext, CancellationToken)` (protected),
  `ProtocolBuilder ConfigureProtocol(ProtocolBuilder)` → `base.ConfigureProtocol(b).SendsMessage<Msg>().YieldsOutput<string>()`.

Ответы:
- **Ребро нужно.** `targetId` только выбирает среди получателей по рёбрам. Без ребра a→c (есть a→b→c) сообщение для c пропадает молча.
- **Неизвестный `targetId` — тишина**: ни исключения, ни события, статус `Idle`.
- **`YieldOutputAsync` без `WithOutputFrom(узел)` — тоже тишина**: `WorkflowOutputEvent` не приходит. В `WithOutputFrom` перечислить все узлы.
- `OnMessageDeliveryFinishedAsync` — **один раз на шаг на исполнителя** после всех доставок (b и c → d в одном шаге: два `HandleAsync`, один вызов; f → d шагом позже: ещё один вызов). Из него можно слать сообщения, отдавать итог, добавлять события.
- События из `AddEventAsync` приходят в поток сразу, пока исполнитель ещё работает (NodeStarted на 1 мс, NodeCompleted на 701 мс) — годятся для прогресса. `ExecutorInvokedEvent`/`Completed` относятся к `HandleAsync`, а не к работе в `Finished`.
- **`RequestHaltAsync`**: поток просто заканчивается, **отдельного события halt в нём нет**; статус `Idle` (параллелей нет) или `Running` (параллельный узел ещё работал). Параллельным узлам отменяется `ct`. Код после вызова в том же исполнителе продолжает выполняться.

```csharp
var b = new Node("b", async (m, c, ct) => {
    await c.AddEventAsync(new WorkflowEvent("RepeatLimit"), ct);  // причину сообщить самим
    await c.RequestHaltAsync();
});
var wf = new WorkflowBuilder(a).AddEdge(a, b).AddEdge(a, slow).WithOutputFrom(slow).Build();
// поток: ... WorkflowEvent → конец; status=Running; slow: ОТМЕНЁН
```

### 0.3 Цикл
**Да, без настроек; встроенного предела шагов нет**: 2000 передач a↔b за 47 мс, 2001 `SuperStepStartedEvent`, статус `Idle`. Предел повторов — только свой.

### 0.4 Отмена
- **Токен в `RunStreamingAsync` работу исполнителей НЕ отменяет**: `ct` остаётся неотменённым, запуск кончается нормально (`Idle`, есть итог). Это и есть «отмена = успех».
- **Токен в `WatchStreamAsync(token)` или `run.CancelRunAsync()`**: поток кончается **без исключения и без события**, статус `Running`; `ct` исполнителя отменяется (OCE он получает уже после конца потока).
- Исполнитель, не слушающий `ct`, доработает сам; `DisposeAsync` его ждёт (поток кончился на 201 мс, Dispose вернулся на 1501 мс).

```csharp
using var cts = new CancellationTokenSource(500);
await using var run = await InProcessExecution.OffThread.RunStreamingAsync(wf, msg);
await foreach (var e in run.WatchStreamAsync(cts.Token)) { }
// исключения нет; status == RunStatus.Running; отмену видно только по cts.IsCancellationRequested
```

Ошибка исполнителя (в т. ч. в `OnMessageDeliveryFinishedAsync`): исключения наружу нет.
Из `HandleAsync` — `ExecutorFailedEvent(ExecutorId, Data: Exception)` + `WorkflowErrorEvent(Exception = TargetInvocationException)`.
Из `OnMessageDeliveryFinishedAsync` — **только `WorkflowErrorEvent`, без `ExecutorFailedEvent`**: id узла взять неоткуда, ловить исключение внутри узла самим.
Параллельные соседи по шагу дорабатывают, следующий шаг не запускается, статус `Ended`.
`OperationCanceledException`, брошенный исполнителем самим, выглядит как обычная ошибка.

### 0.5 Hyperlight
**Запускается. Но Python-бэкенд в проекте сейчас сломан**: `Guest.Python 0.8.0` против транзитивных `Api/PInvoke 0.10.0` →
`SandboxException: failed to load Wasm module: … Module was compiled with incompatible Wasmtime version '36.0.14'` на каждом `execute_code`.
С `Hyperlight.HyperlightSandbox.Guest.Python 0.10.0` (проверено через `VersionOverride` в пробе) Python работает.
`Python` — значение по умолчанию `FreehandHyperlightOptions.Backend`; существующие тесты код не исполняют. JavaScript работает и так.

- `HostInputDirectory` → `/input`, **только чтение** (перезапись и создание отклоняются в обоих бэкендах; файл на хосте не изменён). Режима записи на хост нет. Изменения на хосте видны сразу.
- `/output` — запись есть, но это временная область песочницы (свойства для папки хоста у `HyperlightCodeActProviderOptions` нет).
- **`FileMounts` гостю не виден** ни в одном из проверенных путей (`/extra`, `extra`, `/input/extra`, `/output/extra`, без `HostInputDirectory`), хотя описание инструмента его перечисляет. `FileMount(hostPath, mountPath)`.
- Кроме монтирований гость не видит: абсолютные пути хоста, `C:/Windows/win.ini`, `/input/../secret.txt`, junction внутри `/input` — всё отказ.
- JS: вложенные папки `/input` читаются (`read_file(path)`, `write_file`; байты, кириллицу декодировать самим). **Python: читаются только файлы в корне `/input`**; `/input/sub/in.txt` → `OSError [Errno 28]`, `os.listdir('/input')` — тоже.
- **Две песочницы (два провайдера) работают одновременно**: одна 2,0 с занятого цикла, две — 2,0 с (JS и Python 0.10.0).

```csharp
var o = HyperlightCodeActProviderOptions.CreateForJavaScript();
o.HostInputDirectory = folder;                       // единственный рабочий способ дать файлы
using var p = new HyperlightCodeActProvider(o);
var ctx = await p.InvokingAsync(new AIContextProvider.InvokingContext(agent, session, new AIContext()));
var exec = ctx.Tools!.OfType<AIFunction>().Single(t => t.Name == "execute_code");
var r = await exec.InvokeAsync(new AIFunctionArguments { ["code"] = "write_file('/input/a.txt','x')" });
// Error: path must be rooted at /output: /input/a.txt
```

Следствия для плана: «только чтение» обеспечено само собой (сочетание «песочница без записи» допустимо; записи из песочницы на диск нет вовсе);
`agent.Folders` из двух и более папок песочнице отдать нельзя — нужна ошибка схемы («песочница: одна папка») или иное решение; 2б.4 «монтирование только agent.Folders» — через `HostInputDirectory`.

### 0.6 Harness: файлы и одобрения
- `FileAccessProviderOptions { bool DisableWriteTools; bool DisableReadOnlyToolApproval; bool DisableWriteToolApproval; string Instructions }`, `HarnessAgentOptions.FileAccessStore` / `.FileAccessProviderOptions`.
- `DisableWriteTools=true` → только `file_access_read, _read_lines, _ls, _grep`; вызов write: `Error: Requested function "file_access_write" not found.`
- `abstract class AgentFileStore` (abstract: `WriteAsync`, `ReadAsync`, `DeleteAsync`, `ListChildrenAsync`, `FileExistsAsync`, `CreateDirectoryAsync`; virtual: `SearchAsync`, `FindMatchingFilesAsync`). **`FileSystemAgentFileStore` — sealed**: обёртка композицией.
- Пути приходят относительные; корень — `''`. `..` и абсолютные пути отклоняются ещё до вызова хранилища; junction отклоняет внутренний `FileSystemAgentFileStore`.
- **Корневые `ls` и `grep` приходят с `''`** — простая проверка префикса их запрещает. Обёртке надо пропускать корень и фильтровать результат (и предков разрешённых папок).
- Исключение из хранилища модель видит как `Error: Function failed.` без причины. Текст отказа даёт промежуточный слой:

```csharp
public sealed class LimitedStore(string root, string[] folders) : AgentFileStore
{   // Check: full = Path.GetFullPath(path, root); вне folders → throw UnauthorizedAccessException
    public override Task<string?> ReadAsync(string p, CancellationToken ct = default) => this.inner.ReadAsync(this.Check(p), ct);
}
var limited = agent.AsBuilder().Use(async (a, context, next, ct) =>
{
    try { return await next(context, ct); }
    catch (UnauthorizedAccessException ex) { return "Отказ: " + ex.Message; }
}).Build();   // middleware -> Отказ: Путь 'other/s.txt' вне разрешённых папок: src
```

**Одобрение второго агента — тем же способом, что у основного.** `ToolApprovalRequestContent : InputRequestContent` (`string RequestId`, `ToolCallContent ToolCall` → `FunctionCallContent.Name/.Arguments`) приходит в `update.Contents`; поток заканчивается; ответ `request.CreateResponse(bool approved, string? reason)` отправляется следующим запуском того же агента с той же `AgentSession`.
Два агента с висящими одновременно запросами друг другу не мешают. Отказ: инструмент не выполнен, модель получает `Tool call invocation rejected. <reason>`, агент продолжает.

```csharp
List<ChatMessage> next = [new(ChatRole.User, "пиши")];
while (next.Count > 0) {
    var requests = new List<ToolApprovalRequestContent>();
    await foreach (var u in agent.RunStreamingAsync(next, session, cancellationToken: ct))
        requests.AddRange(u.Contents.OfType<ToolApprovalRequestContent>());
    var responses = new List<AIContent>();
    foreach (var r in requests) responses.Add(r.CreateResponse(await handler(r), reason));
    next = responses.Count == 0 ? [] : [new ChatMessage(ChatRole.User, responses)];
}
```

### Отдельные ответы
- (а) Получатели одного шага — одновременно, если работа асинхронная.
- (б) Ребро нужно; неизвестный `targetId` — молчаливая потеря.
- (в) По статусу и событиям одним отличить нельзя. Ошибка: есть `WorkflowErrorEvent`. Отмена: `token.IsCancellationRequested` после цикла. Останов: свой флаг/событие перед `RequestHaltAsync`. Иначе — нормальный итог.
- (г) Только чтение — `HostInputDirectory` всегда только чтение, записи на хост нет; `FileMounts` не работают; две песочницы сразу работают; Python требует гостя 0.10.0.
- (д) Обёртка `AgentFileStore` + `DisableWriteTools`.
- (е) `ToolApprovalRequestContent` в стриме → `CreateResponse` → повторный запуск с той же сессией.

### Рекомендация для сессии исполнения графа
`InProcessExecution.OffThread.RunStreamingAsync<TInput>(workflow, input, sessionId: null, cancellationToken: ct)` + `run.WatchStreamAsync(ct)` — **токен обязательно в `WatchStreamAsync`**; `await using` на `StreamingRun`. `Concurrent` не использовать.
(`Default` вёл себя так же; `OffThread` выбран явно. `RunAsync` не годится: нет прогресса.)

Порядок разбора после цикла: 1) `ct.IsCancellationRequested` → Cancelled; 2) поймана ошибка узла (своя, внутри узла, плюс `WorkflowErrorEvent` как страховка) → NodeFailed; 3) свой флаг предела → RepeatLimit; 4) у узлов есть неполные входы → Starved; 5) Completed.

- Всю работу агента в узле обернуть в `try/catch`: запомнить узел и ошибку в состоянии запуска.
- Все узлы — в `WithOutputFrom`; все цели `targetId` — с ребром `AddEdge`; проверить это тестом (отказы молчаливые).
- События прогресса — `AddEventAsync` со своим наследником `WorkflowEvent`.
- Перед `yield RunFinished` дождаться `run.DisposeAsync()`: после отмены узлы ещё дорабатывают.

### Не проверено
- `WatchStreamAsync`/отмена во время ожидания одобрения *внутри* исполнителя графа (по отдельности проверено и то и другое).
- Ссылки-симлинки на файлы (проверен только junction папки); UNC-пути; `replace`/`delete` через обёртку (те же методы хранилища, не запускались).
- `AllowedDomains` — в пробе не запускались.
- Python: почему не читаются вложенные папки (ограничение гостя или бэкенда) — не выяснялось; Linux/KVM не проверялся.
- Одобрение проверено на `AsHarnessAgent`, не на `FreehandHarnessAgent` с хуками.

## Волна 1 — модель и проверка схемы

Ветка `x-/designer-w1-model-694698`. Код — `src/Freehand.Core/Designer/`, тесты — `tests/Freehand.Tests/Designer/` (107 тестов).

### Расхождения с контрактом плана

| Что | Было в плане | Стало | Почему |
|---|---|---|---|
| `AgentStore.Save` | `Save(AgentDefinition agent, string root)` | `Save(AgentDefinition agent, string workingDirectory, string freehandHome)` | Корень выбирает `agent.IsProject` (проект либо домашняя папка). По одному `root` нельзя понять, проектный ли он, а проверка ссылок нужна только проектному; признак, отдельный от места записи, мог с ним разойтись |
| `WorkflowGraphStore.Save` | `Save(WorkflowGraph graph, string root)` | `Save(WorkflowGraph graph, string workingDirectory, string freehandHome)` | То же: корень выбирает `graph.IsProject` |
| `AgentTools` | только константы | добавлен `public static bool IsKnown(string tool)` | Одно правило «известный инструмент» для разбора файла и для `unknown-tool` |
| Коды `GraphIssue.Code` | 20 кодов | добавлен 21-й: `graph-file-error` | Граф с `Error` иначе давал бы «нет узлов». Этим же кодом — собранный в памяти граф с повтором/пустым id узла (`NodeId`) и связью к несуществующему узлу (`EdgeIndex`) |
| `GraphValidator.StartNodeId` | не считает связи с `MaxRepeats` | не считает ещё и петли (`From == To`) | Петля уже даёт `self-edge`; иначе она добавляла бы ложный `start-count` |
| `WorkflowGraph` | — | у `FilePath`, `IsProject`, `Error` атрибут `[property: JsonIgnore]` | В файл не пишутся и из файла не читаются; сигнатура записи прежняя |

Остальные сигнатуры блока «Контракт» — дословно.

### Правила, которые нельзя вывести из сигнатур

- **Вызов `Save`:** чтобы сохранить в проект — `Save(x with { IsProject = true }, wd, home)`. `Save` возвращает запись, **перечитанную с диска** (с `FilePath`); пользоваться надо ею. Имя приводится `NormalizeName`; пустое после приведения — `ArgumentException`. Запись с `Error is not null` — `InvalidOperationException` (иначе пустая запись стёрла бы файл, который ещё можно исправить). Проект через ссылку — `InvalidOperationException`.
- **Переименование — не дело `Save`:** он пишет в `<корень>/<новое имя>/`, старая папка остаётся. Интерфейс сам вызывает `Delete` для старой записи и сам правит имя агента в узлах графов.
- **Файл с ошибкой прав не даёт.** `AgentStore.Parse` при любой ошибке возвращает `Skills`, `Tools`, `Folders`, `Sites` пустыми, `Model = null`, `Approval = Ask`; `Name`, `Description`, `Prompt` — что удалось прочитать. `WorkflowGraphStore.Parse` при ошибке возвращает пустые `Nodes` и `Edges`. Показывать содержимое испорченного файла интерфейсу нужно чтением файла, не полями записи.
- **Имя обязано совпадать с местом:** `name` в `AGENT.md` ≠ имя папки (после `NormalizeName`) → `Error`; `name` в JSON графа ≠ имя файла (без учёта регистра) → `Error`. Иначе два файла с одним именем: второй молча пропал бы из списка.
- **Что считается ошибкой `AGENT.md`:** пустой файл; нет строк `---`; неизвестный ключ; ключ дважды; строка без `ключ: значение`; строка с отступом (многострочные значения `|`/`>` не поддержаны); незакрытая кавычка или `[`; неизвестное значение `tools` (в том числе `mcp:` без имени сервера и `Shell` с заглавной); `approval` не `ask`/`auto`; имя без латиницы и цифр. Поддержано: списки `[a, b]` и столбиком `- a`, кавычки `"…"`/`'…'`, комментарий ` # …` вне кавычек, строки-комментарии. Нет ключа `approval` — `Ask`.
- **Что считается ошибкой JSON графа:** битый синтаксис; неизвестный ключ на любом уровне; пропущенное обязательное поле (`name`, `nodes`, `edges`, `id`, `agent`, `x`, `y`, `from`, `to`, `kind`, `text`); `null` вместо списка, узла, связи или строки; вид условия не `contains`/`notContains` (число — тоже ошибка); пустой или повторный id узла; связь к несуществующему узлу. Ключи `filePath`, `isProject`, `error` в файле игнорируются.
- **`Discover`** возвращает по одной записи на имя, отсортировано по имени; проектная перекрывает общую. Проектная папка не читается, если ссылкой оказались `.freehand`, `.freehand/agents` (`.freehand/workflows`), папка агента или сам файл. Домашняя папка на ссылки не проверяется — как у скиллов.
- **`Delete`** удаляет папку агента (файл графа) только если `AGENT.md` лежит ровно в `<корень>/<имя>/` (файл `*.json` — прямо в корне) одного из двух корней; иначе `InvalidOperationException` с причиной. Определяет место по `FilePath`, а не по `IsProject`.
- **`reserved-name`:** имена в `ReservedNames` можно передавать и как `/model`, и как `model`; сравнение без учёта регистра.
- **`bad-name`** — про имя графа: оно не приведено к `[a-z0-9-]` или пусто. Имя агента приводит `Parse`/`Save`.
- **`cycle-without-limit`** — один на цикл, `EdgeIndex` — связь цикла с наибольшим номером (нарисованная последней). Условие на связи цикл не ограничивает, нужен именно `MaxRepeats`.
- **`unreachable` в одиночку не встречается.** При единственном начальном узле в недостижимый узел обязана входить связь без предела из такого же недостижимого — это цикл без предела. Поэтому вместе с `unreachable` всегда приходит `cycle-without-limit` (а изолированный узел без входящих — это `start-count`). Требование плана «ровно один `GraphIssue`» для этого кода невыполнимо; тест проверяет полный набор.
- **Правила разрешений** выдаются на каждый узел с этим агентом (`NodeId`); два узла одного агента — две ошибки. Узел с `missing-agent` или `agent-file-error` дальше не проверяется.
- **Волне 2б — повторная проверка перед запуском:** `GraphValidator.Validate(new WorkflowGraph("x", [new GraphNode("n", agent.Name, 0, 0)], []), [agent], context)` — граф из одного узла даёт ровно правила разрешений этого агента. Отдельного метода нет.
- **`PermissionSummary`:** есть `shell` → «полный доступ (оболочка)»; `tools` ровно `[file-read]` → «только чтение»; пусто → «без инструментов»; иначе перечень через запятую («чтение», «запись», «песочница», «поиск в сети», «MCP имя»). Дальше через « · » — папки и сайты, если заданы. Способ подтверждения в строку не входит.
- **Шаблоны:** `researcher` — `[file-read, web-search]`, `auto`; `coder` — `[file-read, file-write, shell]`, `ask`; `tester` — `[file-read, shell]`, `ask`; `reviewer` — `[file-read]`, `auto`. Папок, сайтов, скиллов и модели нет ни у кого. `reviewer` заканчивает отчёт словом `APPROVED` либо списком замечаний и в отказе это слово не пишет; `tester` начинает отчёт с `PASSED` или `FAILED`. У `Templates` нет `FilePath` и `IsProject = false`: при записи шаблона в проект — `with { IsProject = true }`.
- **`GraphTrust`:** согласия — строки в `<home>/trusted-graphs.txt`. В отпечаток входят имя графа, пары «id узла — агент», связи (с условием и пределом) и `AgentStore.Format` каждого агента с `IsProject = true`, стоящего в узлах. Не входят координаты, порядок узлов и связей, пути файлов, агенты из домашней папки, проектные агенты не из этого графа.

### Открытые риски для следующих волн

1. **Волна 3, доверие.** Отпечаток не видит содержимого скиллов. Проектный скилл (`<wd>/.freehand/skills`), названный в `skills` агента, можно подменить без нового вопроса. Чтобы закрыть — добавить в `Fingerprint` содержимое скиллов, а это смена сигнатуры (нужен `SkillRegistry` или список скиллов). Сегодня проектные скиллы и основному агенту загружаются без вопроса, так что дизайнер новой дыры не открывает, но решение — за координатором.
2. **Волна 3, когда спрашивать.** Граф из домашней папки может ссылаться на проектного агента (проектный перекрывает общего с тем же именем). Спрашивать надо не только при `graph.IsProject`, а при `graph.IsProject || есть узел с проектным агентом`; отпечаток такую подмену уже ловит (`Fingerprint_IgnoresHomeAgents`).
3. **Папка графов в `.gitignore`.** В этом репозитории строка `.freehand/workflows/` — графы проекта в git не попадут. Домашнюю `<home>/workflows` девятиэтапный процесс уже использует под файлы `*.lock` (`WorkflowStore.DirectoryPath`); графы читаются только из `*.json`, столкновения нет, но папка общая.
4. **`sandbox-needs-write`** включается только `GraphValidationContext.SandboxNeedsFileWrite`; значение должен дать пункт 0.5 волны 0.

### Проверка

- `dotnet build Freehand.slnx` — 0 предупреждений, 0 ошибок.
- `dotnet test Freehand.slnx` — 490 тестов: 488 прошли, 0 упали, 2 пропущены (существующие `SupertonicSpeechOutputTests`, не для этой ОС); `Freehand.Tests` 447, `Freehand.Avalonia.Tests` 41.
- Мутации для тестов ⚑ — 11 из 11 красные, после возврата `git diff` пуст:

| Тест | Мутация | Итог |
|---|---|---|
| `Parse_UnknownKey_SetsError` | ветка `default` не ставит ошибку | красный |
| `Parse_UnknownTool_SetsError` | проверка значений `tools` выключена | красный |
| `AgentStoreTests.Discover_SkipsLinkedProjectFolder` | убрано `isProject && IsLinked(root)` | красный |
| `AgentStoreTests.Delete_RefusesOutsideRoots` | убрано сравнение с корнями | красный |
| `Parse_UnknownConditionKind_SetsError` | `allowIntegerValues: true` | красный |
| `Parse_UnknownConditionKind_SetsError` | `RespectRequiredConstructorParameters = false` | красный |
| `Validate_EmptyConditionText` | `IsNullOrWhiteSpace(text)` → `text is null` | красный |
| `Validate_CycleWithoutLimit` | связи без предела не попадают в обход | красный |
| `Validate_ShellWithFolders` | условие требует ещё и сайты | красный |
| `Fingerprint_ChangesWhenAgentPromptChanges` | промпт исключён из отпечатка | красный |
| `Fingerprint_ChangesWhenPermissionsChange` | в отпечатке только промпт | красный |

- Не проверено: символическая ссылка на месте самого файла `AGENT.md` / `<граф>.json` (на Windows её создание требует прав; проверены junction на папках `.freehand` и `.freehand/agents|workflows`); поведение на Linux и macOS.

## Волна 2а — исполнение графа

Ветка `x-/designer-w2a-runner-407b2d`. Код — `src/Freehand.Host/Designer/GraphRunner.cs`, `GraphRunEvent.cs`;
тесты — `tests/Freehand.Tests/Designer/GraphRunnerTests.cs` (37 случаев).

### Расхождения с контрактом плана

| Что | Было в плане | Стало | Почему |
|---|---|---|---|
| Конструктор `GraphRunner` | `GraphRunner(NodeInvoker invoke, int reportMaxChars)` | `GraphRunner(NodeInvoker invoke, int reportMaxChars, GraphValidationContext? validation = null)` | Контекст проверки схемы передаёт вызывающий. **Волне 3 передавать обязательно:** без него проверка строгая — Hyperlight считается выключенным, граф с песочницей не запустится, а занятые имена не проверяются |
| `RunAsync` | `…, CancellationToken ct` | `…, [EnumeratorCancellation] CancellationToken ct` | Токен из `WithCancellation` тоже отменяет запуск; вызов прежний |
| Итоги и прогресс | `YieldOutputAsync`/`WithOutputFrom`, `AddEventAsync`, `RequestHaltAsync` (спецификация, журнал волны 0) | Состояние запуска и свой канал событий; останов — отменой своего связанного токена | Поток движка при отмене обрывается, и события из него могли бы пропасть; итог без `WithOutputFrom` теряется молча. От движка нужны только доставка и шаги |
| `AllTargetsHaveEdges_AllNodesInOutput` | «каждый узел объявлен источником итога» | Проверка поведением: сработала каждая связь графа спецификации, итогом по очереди стал каждый узел | Объявлять источники итога больше незачем |

Остальные сигнатуры — дословно.

### Все пути завершения узла

| Что случилось в узле | Что получает вызывающий |
|---|---|
| Нет исходящих связей | `NodeCompleted`; отчёт в `Results`; граф затих — `Completed` |
| Ни одна исходящая связь не сработала | То же |
| Связь сработала | `NodeCompleted`, `EdgeFired` на каждую связь, дальше работают получатели |
| Предел повторов исчерпан | `NodeCompleted`, затем `RepeatLimit`: «Связь … → … исчерпала предел повторов: N». Соседи отменены, другие связи этого узла не срабатывают |
| Агент бросил исключение (и `OperationCanceledException`, если никто не отменял: таймаут HTTP) | `NodeFailed`: «Узел агент (id) завершился ошибкой: …». Соседи отменены |
| Агент бросил из-за чужой остановки | Статус и текст первой причины |
| Отмена вызывающим, узел послушал токен | `Cancelled`; `NodeCompleted` этого узла нет |
| Отмена вызывающим, узел токен не слушает | Ждём его конца; `NodeCompleted` есть, связи не срабатывают, отчёт в `Results` не входит; `Cancelled` |
| Отмена до начала | Только `Cancelled`, узлы не запускались |
| Ожидаемый отправитель ни разу не отчитался | `Starved`: «узел X не дождался отчёта от Y» (все такие узлы — через «; »), итоги других ветвей в `Results` |
| Ожидаемый отправитель отчитался раньше, но не на этом проходе | Узел запускается с его последним отчётом, когда граф затих |
| Движок сообщил об ошибке, бросил исключение или не доставил сообщение | `NodeFailed`: «Ошибка движка графа: …» / «Движок графа не доставил сообщение: A → B» |
| Схема с ошибкой | Только `NodeFailed`: «Граф не запущен: …» |
| Читатель бросил перебор | Узлы отменены, выход из `await foreach` ждёт их конца |

### Правила, которые нельзя вывести из сигнатур

- **Ожидаемые входы** — связи без условия и без предела. Связь-возврат без условия узел не ждёт: иначе он не начал бы работать никогда.
- **Когда узел начинает:** пришли свежие отчёты от всех ожидаемых; либо сработали только условие или возврат, а ожидаемые уже отчитались раньше. Если свежих лишь часть, узел ждёт остальных до затишья всего графа и тогда берёт последние известные. Так возврат, захвативший часть графа (`a→b→c`, `a→c`, `c→b`), не даёт ложного `Starved`, а ветви разной длины — лишнего запуска. Спецификация этот случай не описывает.
- **«Последние известные отчёты предшественников»** — доставленные узлу. Отчёт, чья условная связь не сработала, на вход не попадает.
- **`Results`** — по одному отчёту на узел, последний, в порядке завершения. Узел, который был итогом, а на следующем проходе передал отчёт дальше, из итогов уходит. При `RepeatLimit` отчёта узла, упёршегося в предел, в `Results` нет — он в `NodeCompleted`.
- **Отчёты** в `NodeCompleted` и `Results` полные; усечение до `reportMaxChars` — только на входе узла, пометка «…[усечено]».
- **Имя узла** в сообщениях и заголовках входа — «агент (id узла)».
- **Волне 2б:** `NodeInvoker` обязан слушать `ct`. Не слушает — `RunFinished` придёт только после его конца (предела ожидания нет). Синхронная работа внутри него задерживает параллельные узлы.

### Проверка

- `dotnet build Freehand.slnx` — 0 предупреждений, 0 ошибок.
- `dotnet test Freehand.slnx` — 527 тестов: 525 прошли, 0 упали, 2 пропущены (`SupertonicSpeechOutputTests`, не для этой ОС). Это второй прогон: в первом упал один тест интерфейса, `SessionOrderTests.ResumingUntrackedSession_UsesOriginalCreationTimeFromFolder`, — «The calling thread cannot access this object» в `HeadlessUnitTestSession.EnsureIsolatedApplication`, до тела теста. Похоже на гонку запуска `Avalonia.Headless`; `GraphRunner` там не вызывается. Отдельно этот проект прошёл 4 раза из 4. На master без этой ветки не проверялось.
- `GraphRunnerTests` 40 раз подряд — без падений.
- Мутации — в копиях дерева, рабочее дерево не менялось:

| Мутация | Покраснели |
|---|---|
| ⚑ связь-возврат без `AddEdge` | `AllTargetsHaveEdges_AllNodesInOutput` и ещё 9 |
| ⚑ итог начального узла не записан | `AllTargetsHaveEdges_AllNodesInOutput` и ещё 5 |
| ⚑ операнды `Contains` переставлены | `ConditionOperandsNotSwapped` (2 случая) и ещё 2 |
| ⚑ узел не ждёт всех входов | `Join_WaitsForAllUnconditionalInputs`, `Join_Starved_WhenSourceSkipped` и ещё 2 |
| ⚑ `Starved` не различается | `Join_Starved_WhenSourceSkipped` |
| ⚑ предел: `>=` → `>` | `Loop_RepeatLimit` (2 случая) и ещё 2 |
| ⚑ ошибка узла проглочена | `NodeThrows_RunFinishedNodeFailed` и ещё 2 |
| ⚑ в `NodeInvoker` ушёл `CancellationToken.None` | `Cancel_MidNode_FinishesCancelled` и ещё 4 |
| ⚑ отмена не отличается от прочих причин | `Cancel_MidNode_FinishesCancelled` и ещё 3 |
| узлу дан токен движка, `WatchStreamAsync` без токена | `Cancel_MidNode_FinishesCancelled` и ещё 4 |
| нет `DisposeAsync` | `Cancel_WhileNodeIgnoresToken_FinishesCancelledAfterNodeEnds`, `ConsumerStopsReading_NodeIsStopped` |
| нет запуска с последними известными отчётами | `Join_RepeatWithoutOneSource_UsesLastKnownReport` |
| хватает отчётов за всё время, а не свежих | `Join_RepeatWithUnevenBranches_RunsOncePerPass` |
| **только** `WatchStreamAsync` без токена | **ничего**: узлы останавливает свой токен, и после остановки они ничего не шлют. Токен туда передаётся, но тестом это не доказано |

- Не проверено: пути «ошибка движка» и «сообщение не доставлено» отдельным тестом (первый вызвать нечем, второй виден только в мутации без `AddEdge`); настоящий агент узла и отмена во время ожидания одобрения (волны 2б, 3); узел, который не кончается никогда.

## Волна 2б — агент узла и разрешения

Ветка `x-/designer-w2b-permissions-693290`. Код — `src/Freehand.Host/Designer/NodeAgentRunner.cs`,
`src/Freehand.Agents/FolderLimitedFileStore.cs`; тесты — `tests/Freehand.Tests/Designer/NodeAgentRunnerTests.cs`,
`FolderLimitedFileStoreTests.cs`.

### Сигнатуры для волны 3 (пространство имён `Freehand.Agents.Host`)

```csharp
public delegate Task<bool> NodeApprovalHandler(string nodeId, string agent, string toolName, string argumentsPreview, CancellationToken ct);

public NodeAgentRunner(
    FreehandSettings settings,                 // Hyperlight, Harness.MaximumIterationsPerRequest, Coordinator.MaxInlineSkills
    string workingDirectory,
    SkillRegistry skills,                      // весь реестр; отбор по agent.Skills — внутри
    IReadOnlyDictionary<string, IReadOnlyList<AIFunction>> mcpTools,   // имя сервера → инструменты подключённых серверов
    Func<string?, ModelSelection> selectModel, // agent.Model; null — модель чата
    Func<ModelSelection, IChatClient> clientFactory,   // БЕЗ обёртки координатора: WrapClient вызывает сам класс
    AgentCoordinator coordinator,              // общий с приложением
    NodeApprovalHandler approve,
    FreehandHooks? hooks = null,               // передать хуки приложения, иначе при Enforce=true узлы их обойдут
    int shellTimeoutSeconds = 120,
    string? freehandHome = null);              // домашняя папка Freehand; null — FreehandPaths.Home(). Волне 3 передать runtime.HomeDirectory

public IReadOnlyList<string> ToolNamesFor(AgentDefinition agent);
public Task<string> InvokeAsync(GraphNode node, AgentDefinition agent, string input, CancellationToken ct);
```

- **`mcpTools` собирать группировкой, не `ToDictionary` по имени:** в `McpManager.Statuses` встроенный провайдер и сервер из настроек
  могут иметь одно имя (например, `serper`), а недоверенные серверы стоят там же неподключёнными. Брать `Connected`, имена инструментов —
  из `status.ToolNames`, сами инструменты — из `Mcp.Tools`. Сравнение имён серверов задаёт словарь; в настройках оно без учёта регистра.
- **`argumentsPreview` — полный JSON аргументов, не усечён.** Невидимые символы и смена направления письма в нём заменены кодами `\u202e`. Если интерфейс сокращает его, он обязан показать, что показано не всё:
  иначе человек одобрит команду, хвоста которой не видел.
- `approve` при параллельных узлах вызывается одновременно из нескольких запусков.
- `ToolNamesFor` бросает `InvalidOperationException`, если выдана оболочка, а на компьютере нет ни bash, ни pwsh: диалог доверия должен это пережить.
- `Dispose` пустой: своих ресурсов нет.

### Расхождения с планом

| Что | План | Сделано | Почему |
|---|---|---|---|
| Параметр «домашняя папка» | в конструкторе | нет | Ничему не нужен |
| Инструменты | провайдеры внутри `FreehandHarnessAgent` | один явный список `AIFunction`, собранный в `NodeAgentRunner` | Видно весь набор сразу; перед запуском он сверяется с `ToolNamesFor`, расхождение — отказ запуска |
| `file-write` | «плюс запись» к чтению | **без `file-read` чтения нет** | Спецификация: чтение не отмечено — инструментов нет. `FileAccessProvider` отключить чтение не умеет, лишнее отсекается. `replace` и `replace_lines` тоже требуют обоих прав: ответ «найдено / нет» позволяет подобрать содержимое файла посимвольно |
| Автоодобрение | правило по именам | правил нет; «Выполнять сразу» — инструменты без требования одобрения | Правило сравнивает только имя: MCP-инструмент с именем `file_access_read` прошёл бы без вопроса (тест `Invoke_McpToolNamedLikeFileRead_IsStillAsked`) |
| Текст отказа вне папок | промежуточный слой агента | обёртка самих файловых инструментов | Не зависит от хуков, меньше кода |
| `search_skills` | не упомянут | выдаётся вместе с `load_skill`, по тому же урезанному реестру | На него ссылается текст каталога скиллов |
| `FreehandHarnessAgent` | «новые необязательные свойства» | одно: `ExplicitOnly` | Без общих указаний harness, без совета сохранять скиллы и ставить программы, без правил автоодобрения |

### Правила, которые нельзя вывести из сигнатур

- **Сайты: песочница принимает только адреса со схемой.** На `learn.microsoft.com` из примера спецификации она не запускалась вовсе
  (`invalid URL for network permission`). Домен без схемы превращается в `https://…`; `http://` надо писать явно. Не адрес (`*.microsoft.com`) —
  `InvalidOperationException`. Проверено запуском: другой порт, другая схема, поддомен, `user@host`, путь вне заданного — отказ; перенаправления песочница не выполняет.
- **«Сайты пусто — без ограничения» для песочницы неверно:** пустой список = сети нет совсем. Подпись поля стоит уточнить в интерфейсе.
- **У JavaScript-песочницы `http_get` нет**: сеть из кода доступна только в Python.
- **Песочница не запускается, если процесс — `dotnet.exe`** (`dotnet Freehand….dll`): Hyperlight кладёт рядом с программой
  `hyperlight_surrogate_*.exe`, а в `Program Files\dotnet` писать нельзя (`Failed to create vm: Surrogate process creation failed`).
  Запуск собственного `.exe` работает. Установка приложения в папку без права записи, видимо, даст то же — не проверено.
- **Поиск в сети при «Спрашивать меня»** — один вопрос до запуска узла: поиск исполняет провайдер модели внутри ответа, отдельный запрос
  перехватить нельзя. Отказ — узел работает без поиска.
- Без вопроса при `ask`: чтение файлов, `load_skill`, `search_skills`. Остальное спрашивается.
- Папка из `folders` вне рабочей папки или через ссылку — `InvalidOperationException` при запуске; для песочницы папка обязана существовать.
  Валидатор схемы этого не видит (диск он не читает), поэтому на холсте ошибки не будет.
- Неподключённый MCP-сервер и отсутствующий скилл — `InvalidOperationException` при запуске узла; `ToolNamesFor` имён для них не даёт.
- Из `settings.Hyperlight` узлу достаются бэкенд, память, таймаут и `RequireApproval` (код песочницы тогда спрашивается даже при «Выполнять сразу»). `FileMounts`, `AllowedDomains` и MCP-инструменты приложения в песочницу узла не попадают.
- Итог — последний ответ модели без промежуточных реплик (`HumanInputBridge.FinalText`); пустой ответ — `InvalidOperationException`.
- Гость Python поднят до `0.10.0`; код в нём исполняется в тестах `Sandbox_*`. Без виртуализации эти тесты пропускаются с причиной, другой отказ песочницы — провал.

### Открытые риски — решить до волны 3

1. **Агент с `file-write` и пустым списком папок пишет и в `.freehand/`**: память проекта, скиллы, `AGENT.md`, графы. На текущий запуск
   права не влияют (агенты переданы снимком), но тело проектного скилла читается с диска в момент `load_skill`, а `MEMORY.md` читает
   основной агент. По спецификации это «вся рабочая папка», поэтому не запрещено. Предложение: отпечаток доверия считать перед каждым
   запуском (поправка 7) и решить, запрещать ли узлам запись в `.freehand`, если она не названа в `folders` явно.
2. **`Hyperlight:MountWorkingDirectory = false` узел не учитывает**: по спецификации песочница без списка папок получает рабочую папку.

### Проверка

- `dotnet build Freehand.slnx` — 0 предупреждений, 0 ошибок.
- `dotnet test Freehand.slnx` — 528 тестов: 526 прошли, 0 упали, 2 пропущены (как и до волны); `HarnessRoleRunnerTests` и `HarnessHyperlightTests` не менялись.
- Независимое ревью границ: обходов не нашло; по его находкам закрыты подбор содержимого через `replace` и невидимые символы в вопросе.
- Мутации — 21 из 21 красные (в отдельной копии дерева, рабочее дерево не менялось):

| Тест | Мутация | Итог |
|---|---|---|
| `ToolNamesFor_OnlyRequested` | файловый провайдер отдаёт всё при любом файловом праве | красный |
| `ToolNamesFor_WriteWithoutRead_HasNoReadTools` | запись тянет чтение | красный |
| `ToolNamesFor_Mcp_OnlyThatServer` | инструменты всех серверов | красный |
| `ToolNamesFor_Skills_OnlyListed` | полный реестр скиллов | красный |
| `Invoke_UnsatisfiablePermissions_Throws` | повторная проверка выключена | красный |
| `Validate_SandboxOneFolder` | порог 2 вместо 1 | красный |
| `Read_Outside_Refused` | сравнение без разделителя папки | красный |
| `Read_DotDotEscape_Refused` | путь не нормализуется | красный |
| `Read_ThroughLink_Refused` | ссылки не проверяются | красный |
| `Invoke_Ask_CallsApprovalHandler` | обработчику передан id узла вместо имени агента | красный |
| `Invoke_Ask_Denied_ToolNotExecuted` | ответ игнорируется | красный |
| `Invoke_Ask_ShellSandboxMcp_AllAskedInOneBatch` | действия без требования одобрения | красный |
| `Invoke_ToolNotGranted_NotExecuted` | оболочка подключена без права | красный |
| `Invoke_ToolNotGranted_NotExecuted` | то же, но сверка набора включена | красный |
| `Invoke_McpToolNamedLikeFileRead_IsStillAsked` | вернулось правило автоодобрения по имени | красный |
| `Sandbox_SeesOnlyItsFolder_ReadOnly` | смонтирована вся рабочая папка | красный |
| `Sandbox_ReachesOnlyListedSites` | домены приложения добавлены к сайтам | красный |
| `Sandbox_BareDomain_Runs_BadSite_Throws` | домен без схемы передаётся как есть | красный |
| `ToolNamesFor_WriteWithoutRead_HasNoReadTools` | правка на месте без права чтения | красный |
| `Invoke_Auto_AppRequiresSandboxApproval_StillAsks` | RequireApproval не учитывается | красный |
| `Invoke_Ask_PreviewShowsInvisibleCharacters` | невидимые символы как есть | красный |

- Не проверено: сеть песочницы на настоящих сайтах по https (проверено на 127.0.0.1); Linux и macOS; живая модель; настоящий MCP-сервер;
  исполняет ли провайдер модели `web_search`; короткие имена 8.3 запуском (сравнение строковое, несовпадение — отказ).

### Доработка: запись в `.freehand/` закрыта (решение пользователя)

Закрывает открытый риск 1 выше. Проверка — в `FolderLimitedFileStore.CheckWrite`; сигнатуры не изменились, `NodeAgentRunner` не правился.

- Запись, правка на месте, удаление и создание папок в `<рабочая папка>/.freehand/` — отказ с текстом, который видит модель; чтение и поиск работают.
- Открывает запись только папка из `folders`, лежащая в `.freehand` (или она сама), и только внутри себя: `[.freehand/skills]` не открывает
  `.freehand/agents`. Пустой список и `[.]` запись не открывают.
- Регистр не различается на всех ОС. Отклоняются `..`, ссылка, короткое имя `FREEHA~1` и `.freehand::$INDEX_ALLOCATION` (на NTFS это та же папка).
  На Windows запись по пути, где первая часть содержит двоеточие, отклоняется всегда.
- На Windows имя с точкой или пробелом в конце отклоняется и при чтении: система снимает по точке за каждый разбор пути, и `.freehand..`
  проходило проверку как чужое имя (найдено автоматическим ревью; воспроизведено тестом до правки).
- Песочница ту же запись не открывает: `/input` только для чтения (`Sandbox_SeesOnlyItsFolder_ReadOnly`). Оболочка и MCP-инструменты этой проверкой не ограничены.

Проверка: сборка без предупреждений; 609 тестов: 607 прошли, 0 упали, 2 пропущены. Мутации — 9 из 9 красные:

| Тест | Мутация | Итог |
|---|---|---|
| `OwnFolder_NotNamed_IsReadOnly` | запись проверяется как чтение | красный |
| `OwnFolder_NotNamed_IsReadOnly` | удаление проверяется как чтение | красный |
| `OwnFolder_NamedSubfolder_WritableOnlyThere` | любая названная подпапка открывает всю .freehand | красный |
| `OwnFolder_WriteByOtherName_Refused` | регистр различается | красный |
| `OwnFolder_WriteByOtherName_Refused` | имя с потоком пропускается | красный |
| `OwnFolder_WriteByOtherName_Refused` | ссылки не проверяются | красный |
| `OwnFolder_Missing_IsNotCreated` | имя с потоком пропускается | красный |
| `OwnFolder_WriteByOtherName_Refused` | точки в конце имени не проверяются | красный (прогон до правки) |
| `Invoke_OwnFolder_AllWriteToolsRefusedWithText` | отказ не переводится в текст | красный |

### Доработка: запись в папки скиллов закрыта (решение пользователя)

- Тем же правилом, что `.freehand`, закрыты `.claude/skills`, `.agents/skills` и папки из настройки `SkillDirectories` внутри рабочей папки.
  Остальное в `.claude` и `.agents` доступно для записи.
- Список — в одном месте: `FolderLimitedFileStore.InstructionFolders`. Он **повторяет** список в `SkillRegistry.Discover` (`Skills.cs` не правился):
  новая папка скиллов там требует правки и здесь. Тест `SkillFolders_NotNamed_AreReadOnly` ловит пропажу папки из нашего списка, но не
  появление новой в `Discover`.
- Список из настроек берётся из `settings.SkillDirectories`.
- Если `SkillDirectories` называет саму рабочую папку или её родителя, запись не закрывается: иначе писать было бы некуда.
- На Windows запись по пути с двоеточием отклоняется в любой его части (раньше — только в первой).

Проверка: сборка без предупреждений; 622 теста: 620 прошли, 0 упали, 2 пропущены. Мутации — 10 из 10 красные:

| Тест | Мутация | Итог |
|---|---|---|
| `SkillFolders_NotNamed_AreReadOnly` | .agents/skills убрана из списка | красный |
| `SkillFolders_NotNamed_AreReadOnly` | папки из настроек не закрываются | красный |
| `SkillFolders_NotNamed_AreReadOnly` | удаление проверяется как чтение | красный |
| `SkillFolders_Named_OpensOnlyThatOne` | любая разрешённая папка открывает закрытую | красный |
| `SkillFolders_WriteByOtherName_Refused` | регистр различается | красный |
| `SkillFolders_WriteByOtherName_Refused` | двоеточие пропускается | красный |
| `SkillFolders_WriteByOtherName_Refused` | точка и пробел в конце пропускаются | красный |
| `SkillFolders_WriteByOtherName_Refused` | ссылки не проверяются | красный |
| `SkillDirectories_OutsideOrRoot_ChangeNothing` | рабочая папка в настройке закрывает всё | красный |
| `Invoke_SkillDirectoriesFromSettings_AreReadOnly` | настройка не передана | красный |

### Доработка: цели ссылок и домашние папки

- **Конструктор:** добавлен последний необязательный параметр `string? freehandHome = null`; без него берётся `FreehandPaths.Home()`.
  Волне 3 передать `runtime.HomeDirectory`: домашняя папка runtime может отличаться от значения по умолчанию.
- Закрыты для записи настоящие папки и файлы, куда ведут ссылки **на** закрытую папку и **из** неё, в том числе цепочкой, через ссылку в
  родительской папке и когда сама рабочая папка открыта через ссылку. Папку, названную в `folders` явно, это не закрывает.
- Домашняя папка Freehand и `~/.agents/skills` закрыты, когда лежат внутри рабочей. Когда лежат снаружи — закрыты цели ссылок, которые стоят
  прямо в `~/.agents/skills`, `<домашняя>/skills`, `<домашняя>/agents` и папках из `SkillDirectories` и ведут внутрь проекта. Следствие: проект, чей
  скилл подключён ссылкой в общую папку, узлу править нельзя, пока папка скилла не названа в `folders`.
- Ссылка на всю рабочую папку и рабочая папка, совпавшая с домашней, запись не закрывают; в последнем случае `skills` и `agents` закрыты,
  а остальное (`MEMORY.md`, настройки) — нет.
- Закрытые папки обходятся при каждом запуске узла; на очень больших деревьях это время не измерялось.
- **Не проверено на macOS:** похожие буквы Юникода (`.claude/ſkills` вместо `.claude/skills`). Диск macOS может счесть их той же папкой,
  наше сравнение — нет. Код не менялся по решению координатора.
- Предел в 40 переходов по ссылкам (`MaxLinks`) мутацией на Windows не доказан: без него тест со ссылками по кругу тоже зелёный. Оставлен
  как защита от переполнения стека на Linux и macOS, там не запускалось.

Проверка: сборка без предупреждений; 629 тестов: 627 прошли, 0 упали, 2 пропущены. Мутации — 11 красных, одна зелёная (предел переходов, выше):

| Тест | Мутация | Итог |
|---|---|---|
| `SkillFolders_LinkTargets_AreReadOnly` | цели ссылок не закрываются | красный |
| `SkillFolders_LinkTargets_AreReadOnly` | ссылки внутри папки скиллов не обходятся | красный |
| `SkillFolders_LinkTargets_AreReadOnly` | ссылка в родителе папки не раскрывается | красный |
| `SkillFolders_LinkTargets_WorkingDirectoryIsLink` | настоящий путь не сверяется с настоящей рабочей папкой | красный |
| `SkillFolders_OutsideWithLinkInside_TargetIsReadOnly` | внешние папки не просматриваются | красный |
| `Invoke_FreehandHomeLinksIntoProject_TargetsAreReadOnly` | skills домашней папки не просматривается | красный |
| `Invoke_FreehandHomeLinksIntoProject_TargetsAreReadOnly` | agents домашней папки не просматривается | красный |
| `SkillDirectories_OutsideOrRoot_ChangeNothing` | рабочая папка закрывается целиком | красный |
| `Invoke_UserFolders_AreReadOnlyByDefault` | ~/.agents/skills не закрыта | красный |
| `Invoke_UserFolders_AreReadOnlyByDefault` | нет домашней папки по умолчанию | красный |
| `Invoke_FreehandHomeInsideWorkingDirectory_IsReadOnly` | параметр не передан хранилищу | красный |

## Волна 2в — холст дизайнера

Ветка `x-/designer-w2v-canvas-6e5f81`. Код — `Views/AgentsView.axaml(.cs)`, `ViewModels/AgentsViewModel.cs`,
`ViewModels/AgentGraphModels.cs`; тесты — `tests/Freehand.Avalonia.Tests/AgentsViewTests.cs`.

### Для волны 3

- Контракт `AgentsViewModel` — дословно: `AttachRuntime`, `Refresh`, событие `GraphRunRequested(graph, agents, task)`.
  Событие приходит только для сохранённого графа без ошибок схемы; перед ним диск перечитывается. Подписчика пока нет:
  кнопка «Запустить задачу» строку задачи очищает, и больше ничего не происходит.
- `agent.Model` интерфейс пишет как `подключение/модель` (значения из `Settings.ListAvailableModels()`); разбор — как в
  `FreehandRuntime.SwitchModelByQuery`: до первого `/` — подключение, остальное — id модели.
- Встроенные команды чата для `ReservedNames` (список в `AgentsViewModel.ChatCommands`, плюс имена скиллов):
  `allow, approve, archive, cancel, clear, context, deny, details, edit, exclude, exit, help, history, include, logs,
  mail, mcp, model, new-task, pause, quit, resume, retry, return, show, skill, skill-builder, skills, speak, status,
  stop, tasks, thinking, voice, workflow`. Новая команда чата — добавить сюда же.

### Решения интерфейса, которых нет в макете

- Новые агенты, шаблоны и графы создаются в проекте (`.freehand/agents`, `.freehand/workflows`), то есть для них
  волна 3 покажет диалог доверия.
- У карточки агента своя кнопка «Сохранить агента»; «Сохранить» под холстом пишет только граф.
- Ничего не выбрано — справа свойства графа: имя и «Удалить граф» с подтверждением.
- Несохранённые правки графа и карточки агента переживают переход на другой узел, граф и раздел (в памяти; при
  закрытии приложения теряются без вопроса).
- Связь, нарисованная между нижними выводами, сразу получает предел `DefaultMaxRepeats`. Встречная связь без предела
  тоже идёт дугой снизу — иначе легла бы поверх прямой.
- На карточке узла показан его id: тексты `GraphValidator` называют узлы по id, а не по имени агента.
- Ошибки схемы показываются списком по `GraphIssue` без разбора кодов — новый `sandbox-one-folder` появится сам.

### Грабли `NodeEditorAvalonia` сверх пробы

- `DrawingNode` и его `Panel` требуют явных `Width`/`Height` — без них узлы есть в дереве, но не нарисованы.
- Горизонтальный `ScrollViewer` вокруг разметки раздувает колонку холста до ширины всего листа.
- Чтобы убрать правку подписи на месте и покрасить связь с ошибкой, скопирована тема `Connectors`
  (из исходников пакета, commit `20a96c9`); при обновлении пакета сверить.
- Связи между парой узлов библиотека сравнивает по выводам, а выводов у узла четыре: дубли и петли отсекает свой
  `ConnectionValidator`.

### Расхождения и ограничения

- Коммиты не по задачам 2в.1–2в.5: вид и модель представления одни на все задачи и по частям не собирались бы.
- При окне 1500 px холсту остаётся около 490 px: граф уменьшается до читаемого (не мельче 0,55), дальше — панорама и
  масштаб колёсиком. Окна уже примерно 1100 px не проверялись и холст там будет узким.
- В живом приложении мышью не проверялось — только `Avalonia.Headless`.

### Проверка

- `dotnet build Freehand.slnx` — 0 предупреждений.
- `dotnet test Freehand.slnx` — 513 тестов: 511 прошли, 2 пропущены (`SupertonicSpeechOutputTests`), 0 упали.
- UI-набор трижды: 64 из 64.
- С разрешения пользователя в `AvaloniaHostTests` ожидаемое число пунктов меню 11 → 12, в перечень названий
  добавлены «Агенты», в словарь «раздел → представление» — `AgentsView`. Остальные проверки не менялись.
- Мутации ⚑ красные: галочка «Запись файлов» → `file-read` (`PermissionCheckboxes_MapToTools`); условие не пишется в
  граф (`SaveLoad_RoundTrip`); `CanRun` не смотрит на ошибки (`InvalidGraph_DisablesRun_ShowsIssues`).

### Доработка (после приёмки и ревью стыков)

- **Масштаб.** Граф открывается в натуральную величину: по центру, а если не помещается — от левого верхнего края с
  отступом 24. Сам уменьшается только когда целиком встаёт не мельче 0,85 (`AgentsView.MinReadableScale`: подпись
  12 px → около 10 px). Расстановка выполняется при смене графа; перечитывание с диска сдвиг и масштаб не сбрасывает.
  Заменяет прежнее «не мельче 0,55». Следствие: при окне 1500 px из графа спецификации виден первый узел и часть
  второго, дальше — панорама или колесо.
- **Р3, Р8.** Список MCP — настроенные серверы, `runtime.Mcp.Statuses` и названные в файле, без учёта регистра;
  не подключённый помечен «— не подключён», галочку поставить можно. Сохранение пишет имя так, как в настройках.
- **Р2.** Подписи полей папок и сайтов и комментарий у `AgentDefinition.Sites` приведены к решению «пустой список
  сайтов — сети нет».
- Подпись «Запись в .freehand закрыта…» описывает запрет, который делает доработка 2б: пока её нет в master, подпись
  обещает больше, чем исполняется.
- Проверка: `dotnet test Freehand.slnx` — 590 тестов, 0 упали, 2 пропущены; UI-набор трижды; мутация ⚑
  (сравнение имён MCP с учётом регистра) — красная.
- **Узкое окно (замечание волны 3).** При 1000–1900 px кнопки под холстом, в карточке и в списках целиком видны и
  нажимаются: боковые колонки сужаются (левая 145–170, правая 230–280 — `AgentsView.axaml.cs`), кнопки под холстом
  переносятся. Проверено настоящими нажатиями в headless на 1000, 1200, 1500, 1900 px
  (`Buttons_StayInsidePanes_AndRunIsClickable`); 594 теста, 0 упали. Окна уже 1000 px не проверялись.
- **Финальное ревью, Б1.** Пока у агента из узла открытого графа есть несохранённые правки карточки, запуск невозможен:
  «Запустить» и «Запустить задачу» неактивны, под холстом «Сохраните агента X», в `Run`/`StartRun` та же проверка
  (`CanRun`). Агент помечен «●» в списке и «● не сохранён» на узле; узел показывает сохранённое. Команда `/имя` из чата
  читает диск и черновиков не видит.
- **Н1.** `AgentsViewModel.Refresh` не сбрасывает строку задачи и текст, выбор, карточку с черновиком, масштаб и сдвиг;
  не изменившийся на диске граф не пересоздаётся. `MainWindowViewModel` не менялся. Следствие: список скиллов и MCP в
  уже открытой чистой карточке обновляется при повторном выборе агента. Диск по-прежнему читается в потоке интерфейса.
- **Н4.** Подписи: папки (.freehand и скиллы), удаление агента (вся папка, с путём), подсказка у «Записи файлов».
- Проверка: 699 тестов, 0 упали, 2 пропущены; UI-набор трижды по 95; пять мутаций красные.

## Ревью стыков волны 2 (координатор, перед волной 3)

Волны 2а, 2б, 2в слиты в master (`0c80a6b`); сумма: сборка без ошибок, 588 тестов, 0 падений. Независимое ревью стыков (Opus, чтение кода) — сливать можно; ниже то, что обязана учесть волна 3 и доработки.

Сокращения: NAR = `src/Freehand.Host/Designer/NodeAgentRunner.cs`, GR = `src/Freehand.Host/Designer/GraphRunner.cs`, AVM = `src/Freehand.Agents.Avalonia/ViewModels/AgentsViewModel.cs`, RT = `src/Freehand.Host/FreehandRuntime.cs`, Chat = `src/Freehand.Agents.Avalonia/ViewModels/ChatViewModel.cs`. Номера строк — на момент `0c80a6b`.

### Риски

| № | Что | Кто чинит |
|---|---|---|
| Р1 | **Отмена во время вопроса одобрения.** GR ждёт конца всех узлов, NAR ждёт `approve(..., ct)`, а существующее одобрение в чате (`Chat` ~700–711, `Models/ChatMessageItem.cs` ~212) токен не принимает: его `TaskCompletionSource` завершает только кнопка. «Стоп» или падение параллельного узла не дадут `RunFinished`, пока человек не ответит | Волна 3: обработчик одобрения узла обязан слушать `ct` (закрыть карточку и вернуть отказ). Тесты ⚑: «Стоп» во время вопроса и падение соседнего узла во время вопроса |
| Р2 | **Пустой `Sites`.** Интерфейс и комментарий в `AgentDefinition.cs` обещают «пусто — без ограничения», а песочница с пустым списком работает без сети | Решение: пустой список = сети в песочнице нет. Доработка 2в: подпись поля и комментарий; спецификация поправлена |
| Р3 | **Имена `mcp:<сервер>`.** AVM (~734) берёт имена из `ListConfiguredMcpServers()`, где нет встроенных провайдеров (`serper`, `mcp-search`) — они только в `runtime.Mcp.Statuses`; а неподключённый сервер в списке есть, но узел упадёт | Доработка 2в: объединить настроенные имена с `Mcp.Statuses` без учёта регистра, неподключённые пометить |
| Р4 | **Ошибки, которых схема не видит:** папка вне рабочей, сайт с маской или мусором, пропавший скилл, неподключённый MCP — «Запустить» активна, узел падает `NodeFailed` после работы предыдущих | Волна 3: правила `bad-site` и `folder-outside` в `GraphValidator`; сверка скиллов и MCP всех узлов в `GraphRunHost` до первого узла |
| Р5 | **`GraphValidationContext` строится в трёх местах.** У GR по умолчанию Hyperlight выключен | Волна 3: третий аргумент `GraphRunner` передавать всегда, из настроек runtime |
| Р6 | **`ReservedNames`.** Список команд чата — приватный в проекте Avalonia (AVM ~145), из Host не виден | Волна 3: в Host передавать имена скиллов; занятость команд остаётся за интерфейсом и порядком разбора `/имя` |
| Р7 | **`reportMaxChars`** нигде не задан; усечение оставляет начало, вывод в последней строке отчёта получатель не увидит | Волна 3: брать `Coordinator.SubagentResultMaxChars`. Усечение середины — отдельным решением, не сейчас |
| Р8 | **Регистр имён MCP.** Настройки сравнивают без учёта регистра, AVM (~51) — с учётом | Доработка 2в: `OrdinalIgnoreCase` |

### Проверено ревью, расхождений нет

Сигнатура `NodeAgentRunner.InvokeAsync` совпадает с `NodeInvoker`; NAR не глотает `OperationCanceledException`, GR выбирает `Cancelled`/`NodeFailed` по токену вызывающего; `sandbox-one-folder` действует во всех трёх местах и показывается интерфейсом без списка кодов; пустой `Folders` везде «вся рабочая папка»; голый домен NAR превращает в `https://…`; усекает только движок; в `Directory.Packages.props` дублей нет, Hyperlight Api/PInvoke/Guest.Python — 0.10.0, NodeEditorAvalonia не тянет ReactiveUI.

### Что нужно знать волне 3

1. **Фабрика клиента — `rawChatClientFactory` (RT ~332), не `chatClientFactory` (~333).** Вторая обёрнута для основного чата (поток `main`, промпт проекта, подстановка инструментов основного агента при переполнении). Компилятор разницу не поймает.
2. **Модель узла:** `null` → `CurrentSelection with { Reasoning = CurrentReasoning }`; `подключение/модель` → разрезать по первому `/` и `Settings.Resolve(подключение, модель)`. `SwitchModelByQuery` не вызывать (переключает модель чата). Ключ добавить в `Journal.AddSecret`, как в `SwitchModel` (RT ~1482).
3. **`mcpTools`** собирать на каждый запуск из `Mcp.Statuses` с `Connected` и `Mcp.Tools` по `status.ToolNames`; `ToolCatalog` не годится (пуст при `ExposeMcpToolsInSandbox`). Во время запуска графа не допускать `ReloadMcpAsync`.
4. **`NodeAgentRunner` создавать на запуск**, не на приложение: `WorkingDirectory`, `Skills`, `Mcp` у runtime меняются.
5. **Одобрение:** соблюдать `ct` (Р1); вопросы параллельных узлов приходят одновременно и не из потока интерфейса — нужны `dispatch` и несколько карточек сразу; `argumentsPreview` показывать целиком как есть (в нём защита от невидимых символов).
6. **Хуки:** передать `runtime.Hooks`, иначе при `Enforce=true` узлы их обойдут.
7. **«Стоп» и занятость:** `CancelCurrent()` отменяет только `runningCts`; `RunGraphAsync` выставляет его под `cancelGate` и снимает в `finally`; чат держит `IsBusy`.
8. **Очереди `hookQueue` и `coordinatorQueue`** разбирает только `ExecuteTaskAsync` (RT ~1860–2050): во время графа их тоже разбирать, иначе события узлов попадут в следующий обычный ход чата.
9. **Диалог доверия:** `ToolNamesFor` бросает исключение, если оболочки нет, и молча не называет инструменты неподключённого MCP — рядом показывать сам `agent.Tools`, папки и сайты.
10. **`GraphRunRequested`** приходит в потоке интерфейса с сохранённым графом и всеми агентами. Команда `/имя` это событие минует, поэтому проверка доверия и схемы стоит в общем для обоих входов месте.
11. **Итог:** `RunFinished` — единственный источник статуса. При `RepeatLimit` отчёта узла, упёршегося в предел, в `Results` нет: брать из `NodeCompleted`.
12. **Не проверено:** прерывает ли Hyperlight идущий `execute_code` по токену (`ExecutionTimeoutSeconds` по умолчанию не задан) — проверить запуском; если не прерывает, задать таймаут узлу.

### Решения пользователя и координатора

- **Запись в `.freehand/` закрыта** (решение пользователя): файловые инструменты узла не пишут в `<рабочая папка>/.freehand/`, пока она не названа в `folders` агента явно; читать можно. Агент с оболочкой может всё — это написано на его карточке. Делает доработка 2б.
- **Отпечаток доверия считать перед каждым запуском** (а не только при первом) — волна 3.
- **`Hyperlight:MountWorkingDirectory=false`** узел не учитывает: оставить, песочница узла получает папку по своим разрешениям; записать в справке настройки не требуется.
- Проекты собираются под `net11.0` (`Directory.Build.props`), хотя `CLAUDE.md` говорит о .NET 10 — расхождение документации, ветки его не меняли.

## Волна 3 — запуск из приложения

Ветка `x-/cool-robinson-2af397`. Код — `src/Freehand.Host/Designer/GraphRunHost.cs`, `FreehandRuntime.RunGraphAsync`,
`ViewModels/ChatViewModel.Graph.cs`, `Views/GraphTrustDialog.axaml(.cs)`; тесты — `GraphRunHostTests.cs`, `GraphRunTests.cs`.

### Сигнатуры

```csharp
// FreehandRuntime — первые пять параметров дословно по плану
IAsyncEnumerable<GraphRunEvent> RunGraphAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task,
    NodeApprovalHandler approve, CancellationToken ct,
    Func<GraphTrustPrompt, Task<bool>>? askTrust = null,   // не передан — непроверенный граф проекта не запускается
    Action<RuntimeStreamEvent>? onEvent = null);           // события хуков и координатора за время запуска

string GraphTrust.Fingerprint(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, IReadOnlyList<SkillDefinition> skills);
Task ChatViewModel.RunGraphAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task);   // оба входа: кнопка и /имя
```

### Риски ревью

| Риск | Чем закрыт | Чем доказан |
|---|---|---|
| Р1 | `GraphRunHost` обрывает ожидание ответа по токену, даже если обработчик его не слушает; чат меняет карточку на «Вопрос узла … закрыт» | `RunGraph_CancelDuringApproval_FinishesCancelled`, `RunGraph_SiblingFailsDuringApproval_FinishesNodeFailed`, `StopButton_DuringApproval_ClosesQuestion`, `SiblingFails_DuringApproval_ClosesQuestion` |
| Р4 | Правила `folder-outside` и `bad-site`; до первого узла — скиллы, MCP, модель, ссылки в папках, папка песочницы, оболочка, повтор имён инструментов | `Validate_FolderOutside`, `Validate_BadSite`, `RunGraph_MissingParts_RefusedBeforeFirstNode` |
| Р5 | Контекст проверки собирает `GraphRunHost` из настроек и передаёт и своей проверке, и `GraphRunner` | `RunGraph_CancelDuringSandboxCode_Finishes`: граф с песочницей запускается |
| Р6 | В Host — только имена скиллов. Порядок разбора `/имя`: команда чата → скилл → граф | `SlashUnknown_FallsBackToSkills`, `SlashGraphName_RunsGraph` |
| Р7 | `ToCoordinatorOptions().SubagentResultMaxChars` (8000) | `RunGraph_LongReport_TruncatedToCoordinatorLimit` |

### Решения

- **Доверие спрашивается и третьим случаем:** граф и агенты домашние, но названный у агента скилл лежит в рабочей папке (проектный
  перекрывает одноимённый домашний). Иначе чужой текст исполнялся бы как промпт без вопроса. Шире, чем в поправке 7.
- **Проектный скилл — любой, чей файл внутри рабочей папки** (`.freehand`, `.claude`, `.agents`). В отпечаток входит вся папка скилла,
  у скилла одним файлом — соседняя `scripts`: `load_skill` называет её файлы агенту. Ссылка на папку внутри скилла — отказ запуска.
- Отпечаток пересчитывается после ответа: сменился — запуска нет и согласие не сохраняется.
- **Папка в `folders` — только относительная.** Полный путь даёт `folder-outside`, даже если ведёт внутрь: рабочей папки проверка не знает,
  а агент общий для разных проектов. Правило видно на холсте без правок раздела «Агенты».
- **Модель узла без `/`** — отказ с текстом, а не догадка. Модель чата берётся на момент запуска.
- **MCP и граф исключают друг друга:** во время графа `ReloadMcpAsync`, запись, удаление и импорт серверов и смена рабочей папки бросают
  `InvalidOperationException` до изменения файлов; во время переподключения не стартует граф.
- Чат занят — задача из раздела «Агенты» возвращается в поле ввода командой `/имя задача`.
- При `RepeatLimit` отчёт упёршегося узла берётся из `NodeCompleted` и показывается как «Что успели».
- **`Views/MainWindow.axaml.cs`** — одна строка сверх списка файлов: диалогу нужно окно-владелец, там же подключён диалог MCP.
- У диалога нет кнопки по Enter: стиль красит её как основную, и основных было бы две. Esc — «Отмена».

### Факты

- **Hyperlight прерывает идущий код по токену** (пункт 12 ревью): `while True` остановлен, за 4 с после конца запуска процесс и песочницы
  заняли 0,05 с процессора. Таймаут узлу не нужен.
- Ход графа в контекст сессии не пишется: после перезапуска приложения в ленте его нет, основной агент отчётов не видит.
- Токены и стоимость узлов в строку состояния не попадают.

### Проверка

- `dotnet build Freehand.slnx` — 0 предупреждений, 0 ошибок.
- `dotnet test Freehand.slnx` — 635 тестов: 633 прошли, 0 упали, 2 пропущены (те же, что и до волны). Существующие тесты
  не менялись. UI-набор после последней правки кода прогнан трижды: 78 из 78.
- Мутации — 19 из 19 красные (в отдельной копии дерева на `c20609d`, до последней правки доверия):

| Мутация | Красный тест |
|---|---|
| оболочка выдаётся без права | `RunGraph_NodeWithoutShell_CannotRunShell` |
| ответ не спрашивается у обработчика | `RunGraph_Approval_RoutedToHandler` |
| токен отмены не передан движку | `RunGraph_Cancel_FinishesCancelled` |
| ожидание ответа не слушает токен (два прогона) | `RunGraph_CancelDuringApproval_FinishesCancelled`, `RunGraph_SiblingFailsDuringApproval_FinishesNodeFailed` |
| сверка скиллов, MCP и папок отключена | `RunGraph_MissingParts_RefusedBeforeFirstNode` |
| доверие спрашивается только при `graph.IsProject` | `ProjectGraph_NoOneToAskOrDeclined_DoesNotRun`, `HomeAgentWithProjectSkill_IsAsked` |
| отказ в доверии не останавливает | `ProjectGraph_NoOneToAskOrDeclined_DoesNotRun` |
| скиллы не переданы в отпечаток | `Trusted_NotAskedAgain_UntilContentChanges` |
| нет повторного отпечатка после ответа | `SkillChangedWhileAsking_DoesNotRun` |
| скиллы исключены из хеша | `Fingerprint_ChangesWhenProjectSkillChanges` |
| выход через `..` не считается | `Validate_FolderOutside` |
| схема адреса не проверяется | `Validate_BadSite` |
| клиент узла создаётся по модели чата | `Runtime_RunGraph_UsesNodeModel_AndBlocksMcpReload` |
| `CancelCurrent` не видит граф | `Runtime_CancelCurrent_StopsGraph` |
| карточка вопроса не закрывается | `StopButton_DuringApproval_ClosesQuestion`, `SiblingFails_DuringApproval_ClosesQuestion` |
| «Отмена» в диалоге отвечает согласием | `TrustDeclined_DoesNotRun` |
| агенты исключены из отпечатка | `TrustedGraph_ChangedAgent_AsksAgain` |
| чат обходит диалог | `TrustDeclined_DoesNotRun`, `ProjectGraph_FirstRun_ShowsTrustDialog` |

- Снимки — `.claude/process/renders/graph-*.png` этого worktree, светлая и тёмная тема.
- **В живом приложении не проверено:** порт локальной модели `localhost:48000` принимает соединение и сразу его закрывает.
- Не проверено также: настоящий MCP-сервер внутри графа; хуки с `Enforce=true` на узлах графа; Linux и macOS.

### Дополнение: проектный агент с оболочкой и «выполнять сразу»

`NodeAgentRunner` доверия не проверяет: `approval: auto` и `shell` в чужом `AGENT.md` исполняются без вопросов. Граница — `GraphRunHost.CheckAsync`,
до первого узла. Все входы:

| Вход | Путь до проверки |
|---|---|
| Кнопка «Запустить» | `AgentsViewModel.GraphRunRequested` → `MainWindowViewModel` → `ChatViewModel.RunGraphAsync` → `FreehandRuntime.RunGraphAsync` → `GraphRunHost.RunAsync` |
| Команда `/имя` | `ChatViewModel.HandleSlashCommandAsync` → `ChatViewModel.RunGraphAsync` → дальше то же |
| Прямой вызов `FreehandRuntime.RunGraphAsync` | `GraphRunHost.RunAsync`; без `askTrust` — отказ |

`new GraphRunner` и `new NodeAgentRunner` в `src/` есть только внутри `GraphRunHost.RunAsync` (поиск по коду). Оба класса публичные: новый код,
создающий их сам, проверку минует — так делать нельзя.

Мутации (9 из 9 красные; «ядро» — `GraphRunHostTests`, «интерфейс» — `GraphRunTests`, там каждый тест идёт и через `/имя`, и через кнопку):

| Мутация | Красный тест |
|---|---|
| доверие не проверяется (ядро, интерфейс) | `ProjectAutoShellAgent_NoCommandBeforeTrust`, `ProjectAutoShellAgent_TrustDeclined_NothingRuns` |
| отказ не останавливает (ядро, интерфейс) | `ProjectAutoShellAgent_TrustDeclined_NothingRuns` |
| узлы стартуют, не дожидаясь ответа (ядро, интерфейс) | `ProjectAutoShellAgent_NoCommandBeforeTrust` |
| `approval` и `tools` вне отпечатка (ядро, интерфейс) | `ProjectAgent_PermissionsChanged_AsksAgain` |
| спросить некого — запуск разрешён (ядро) | `Runtime_ProjectAutoShellAgent_WithoutAsker_NothingRuns` |

Полный прогон после дополнения: 647 тестов, 645 прошли, 0 упали, 2 пропущены.

**Находка для раздела «Агенты»:** при ширине окна 1200 px кнопка «Запустить» обрезана краем холста, и нажатие в её середину не срабатывает.
При 1500 px всё в порядке. `AgentsView.axaml` занят другой сессией, не правил.

### Дополнение: финальное ревью (поверх `c2b722c`)

- **Н2.** `GraphRunHost` передаёт домашнюю папку runtime в `NodeAgentRunner`; раньше бралась папка по умолчанию, и нестандартная домашняя папка
  внутри рабочей оставалась открытой для записи узлам.
- **Несохранённое.** `/имя` не запускает граф, пока в разделе «Агенты» есть правки агента из его узлов или самого графа, в том числе новый или
  переименованный граф, которого на диске ещё нет. Ответ — «Сохраните агента X в разделе «Агенты»…», команда возвращается в поле ввода.
  В `AgentsViewModel` добавлен метод только для чтения `UnsavedBeforeRun(name, onDisk)`.
- **Н4.** В диалоге доверия есть строка «Модель». Выделена, если отличаются модель, подключение или адрес: чат, запущенный с `--base-url`, ходит
  не туда, куда агент с тем же именем подключения (найдено автоматическим ревью). `GraphTrustNode` получил `Model`, `GraphTrustPrompt` — `ChatModel`.
  В отпечаток входит строка `model` агента; адрес подключения из настроек пользователя — нет.
- **Н8.** Имя графа в команде кончается на любом пробельном символе. Команды и скиллы разбираются по-прежнему, только по пробелу.

Проверка: сборка без предупреждений; `dotnet test Freehand.slnx` — 707 тестов: 705 прошли, 0 упали, 2 пропущены; UI-набор трижды по 101, все прошли.
Мутации — 9 из 9 красные:

| Мутация | Красный тест |
|---|---|
| домашняя папка не передана | `FreehandHomeInsideWorkingDirectory_IsReadOnlyForNodes` |
| модель вне отпечатка | `ProjectAgent_ModelChanged_AsksAgain` |
| черновик агента не учитывается | `SlashGraph_RefusesWhenAgentDraftDirty` |
| отказ остаётся и после сохранения | `SlashGraph_RunsAfterAgentSaved` |
| чат не спрашивает о несохранённом | `SlashGraph_RefusesWhenAgentDraftDirty`, `SlashGraph_RefusesWhenGraphUnsaved`, `SlashGraph_RunsAfterAgentSaved` |
| правки графа не учитываются | `SlashGraph_RefusesWhenGraphUnsaved` |
| имя отделяется только пробелом | `SlashGraph_MultilineTask_RunsGraph` |
| другая модель не выделена | `ProjectAgent_OtherModel_HighlightedInDialog` |
| адрес подключения не сверяется | `ProjectAgent_SameModelOtherAddress_HighlightedInDialog` |

В живом приложении по-прежнему не проверено: `localhost:48000` отвергает соединение.

## Итог и известные ограничения (координатор)

Вся функция в master (`c635b8f`). Проверка суммы во временном дереве: `dotnet build Freehand.slnx` — 0 предупреждений, 0 ошибок; `dotnet test Freehand.slnx` — 707 тестов, 705 прошли, 0 упали, 2 пропущены (`SupertonicSpeechOutputTests`, не для этой ОС). Финальное ревью на Opus по всему диффу: блокирующая находка Б1 (запуск с несохранёнными правками агента) исправлена и для кнопки, и для команды `/имя`.

### Не проверено

- **Живое приложение с настоящей моделью**: локальная модель на `localhost:48000` была недоступна; граф researcher→coder→reviewer с реальными ответами не прогонялся ни разу. Мышь и тачпад в живом окне — тоже (только `Avalonia.Headless`).
- Настоящий MCP-сервер внутри графа; хуки с `Enforce=true` на узлах; отмена зависшего вызова MCP; выход песочницы Hyperlight за папку через ссылку внутри неё; Linux и macOS.

### Известные ограничения (не исправлялись сознательно)

1. **Подмена скилла между проверкой и загрузкой.** Отпечаток доверия сверяется до первого узла, а `load_skill` читает файл позже: `git pull` или узел с оболочкой/MCP во время долгого графа может подменить `SKILL.md`. Файловые инструменты узлов этого не могут. Правка: сверять хеш при загрузке или отдавать узлам снимок текста.
2. **Защита папок повторяет правила чтения.** Закрытые для записи папки перечислены отдельно от того, откуда приложение читает скиллы, агентов и графы. Не закрыты три редких случая со ссылками, которые человек сам поставил: граф в домашней `workflows` как ссылка на файл проекта; внешний скилл, чей `SKILL.md` или файл в `scripts` — ссылка внутрь проекта; проект, целиком подключённый как скилл. Надёжная правка: хранилища сами отдают список прочитанных файлов, защита закрывает ровно их.
3. **Похожие буквы Юникода** в имени папки (например `.claude/ſkills`) — не проверено на macOS.
4. **Рабочая папка = домашняя папка Freehand:** закрыты её `skills` и `agents`, а `MEMORY.md`, настройки и `trusted-graphs.txt` — нет.
5. **Адрес подключения не входит в отпечаток доверия:** если пользователь сам сменит адрес сервера в настройках, повторного вопроса не будет (диалог адрес показывает и выделяет).
6. **Классы `GraphRunner` и `NodeAgentRunner` публичные:** новый код, создавший их сам, минует проверку доверия. Сейчас они создаются только в `GraphRunHost`. Правка: сделать внутренними для сборки.
7. **Холст узкий:** при трёх колонках на окне 1200–1500 px помещается один–полтора узла, дальше панорама. Правка: сворачиваемые боковые панели или карточка свойств поверх холста — решение пользователя после живого окна.
8. **Диск читается в потоке интерфейса** при обновлении раздела; узлы делят состояние координатора с основным чатом (переполнение контекста у узла выгружает подключённые по требованию инструменты чата); сообщения хуков во время одного долгого узла появляются в его конце; `reportMaxChars` усекает конец отчёта.
9. **Лишний код:** `GraphValidationContext.SandboxNeedsFileWrite` и правило `sandbox-needs-write` нигде не включаются; пустой `NodeAgentRunner.Dispose`; перегрузка `GraphTrust.Fingerprint` без скиллов используется только тестами. Удаление затрагивает тесты — с согласия пользователя.
10. **Карточка одобрения в чате:** «Разрешить» слева, «Отклонить» справа — существующий элемент основного агента, переиспользован узлами без изменений.
11. **Попутно:** гость Python песочницы Hyperlight поднят с 0.8.0 до 0.10.0 — это чинит `execute_code` и у основного агента. Проекты собираются под `net11.0`, а `CLAUDE.md` говорит о .NET 10; раскладка дизайнера в `CLAUDE.md` не описана.
