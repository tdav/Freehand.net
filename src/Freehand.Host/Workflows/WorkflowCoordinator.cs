using Freehand.Core.Workflows;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

public sealed class WorkflowSettings
{
    public bool Enabled { get; set; } = true;
}

/// <summary>Один протокол ввода и фиксации решений для Avalonia, TUI и --plain.</summary>
public sealed partial class WorkflowCoordinator : IDisposable
{
    private readonly WorkflowStore store;
    private readonly HumanInputBridge bridge;
    private readonly DirectionCatalog catalog;
    private readonly WorkflowWorkspace workspace;
    private readonly HarnessRoleRunner runner;
    private readonly FreehandSettings settings;
    private readonly Func<ModelSelection> selection;
    private readonly McpManager mcp;
    private string session;
    private string? active;
    private bool restoreProject;

    public WorkflowCoordinator(string home, string workingDirectory, FreehandSettings settings,
        Func<ModelSelection> selection, McpManager mcp, string? sessionId = null,
        Func<ModelSelection, IChatClient>? clientFactory = null, bool restoreProject = true)
    {
        this.settings = settings;
        this.mcp = mcp;
        this.selection = selection;
        this.restoreProject = restoreProject;
        session = sessionId ?? Guid.NewGuid().ToString("N");
        store = new(home, workingDirectory);
        bridge = new(Path.Combine(store.DirectoryPath, "input"));
        catalog = new(workingDirectory, home);
        workspace = new(workingDirectory);
        runner = new(settings, selection, clientFactory ?? (s => s.Provider.CreateChatClient(s.Connection)));
    }

    public void Dispose() => runner.Dispose();
    public void ResetSession(string? id)
    {
        session = id ?? NewId();
        active = null;
        restoreProject = false;
    }
    public bool Enabled => settings.Workflow.Enabled;
    public WorkflowSnapshot? Current => Enabled && Find() is { } run ? View(run) : null;
    public static bool IsCommand(string input) => input.TrimStart().Split(' ', 2)[0].ToLowerInvariant() is
        "/skill-builder" or "/cancel" or "/status" or "/workflow" or "/tasks" or "/new-task" or "/resume" or "/show"
        or "/stop" or "/pause" or "/history" or "/return" or "/approve" or "/include" or "/exclude" or "/edit"
        or "/retry" or "/allow" or "/deny" or "/mail";

    private WorkflowRun? Find()
    {
        var run = active != null ? store.Load(active) :
            store.Load(session: session) ?? (restoreProject ? store.Load() : null);
        if (run != null) active = run.Id;
        return run;
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static WorkflowSnapshot Notice(string text) => new("", "", "Freehand", "workflow", text, [], Completed: true);

    public async Task<WorkflowSnapshot> HandleAsync(string input, string? requestId = null, CancellationToken cancellationToken = default)
    {
        if (!Enabled) throw new InvalidOperationException("Процесс агентов выключен.");
        var ct = cancellationToken;
        input = input.Trim();
        var parts = input.Split(' ', 2, StringSplitOptions.TrimEntries);
        var command = parts[0].ToLowerInvariant();
        var arg = parts.Length > 1 ? parts[1] : "";
        var run = Find();

        if (command == "/tasks")
        {
            var list = "Для открытия введите /resume <id>\n" + store.List();
            return run == null ? Notice(list) : View(run, list);
        }
        if (command == "/resume" && arg != "")
        {
            var chosen = store.Load(id: arg, includeClosed: true);
            if (chosen == null) return run == null ? Notice("Задача не найдена.") : View(run, "Задача не найдена.");
            active = chosen.Id;
            return View(chosen);
        }
        if (command == "/new-task")
        {
            if (arg == "") return run == null ? Notice("Введите /new-task и описание.") : View(run, "Введите /new-task и описание.");
            run = null;
            requestId = null;
            input = arg;
        }
        if (run == null && command is "/history" or "/show" or "/mail")
        {
            var last = store.Load(active, includeClosed: true);
            if (last != null && command == "/show" && int.TryParse(arg, out int docNumber))
                return Notice(last.Document(docNumber) is { Length: > 0 } saved ? saved : "Нет документа этого этапа.");
            if (last != null && command == "/mail") return Notice("Mailbox\n" + new SqliteMailbox(store, last.Id).Describe());
            return Notice(last == null ? "История пуста." : store.History(last, int.TryParse(arg, out int n) ? n : null));
        }
        if (run == null && (input.Length == 0 || (input.StartsWith('/') && command is not ("/new-task" or "/skill-builder"))))
            return Notice("Введите описание задачи, /tasks для истории или /skill-builder для создания направления.");
        if (run == null && !string.IsNullOrEmpty(requestId))
            return Notice("Ожидание уже закрыто. Посмотрите /tasks.");

        var fresh = run == null;
        run ??= new WorkflowRun { Session = session, Wait = WaitFor.Finished, Token = NewId() };
        active = run.Id;
        restoreProject = false;
        if (command is "/status" or "/workflow")
            return View(run, $"Задача {run.Id} · версия {run.Revision}\n{run.Skills?.Describe()}\n{run.Diagnostic}");
        if (command == "/mail") return View(run, "Mailbox\n" + new SqliteMailbox(store, run.Id).Describe());
        if (command == "/history") return View(run, store.History(run, int.TryParse(arg, out int rev) ? rev : null));
        if (command == "/show" && int.TryParse(arg, out int number))
            return View(run, run.Document(number) is { Length: > 0 } doc ? doc : "Нет документа этого этапа.");

        FileStream owner;
        try { owner = store.Lock(run.Id); }
        catch (IOException) { return View(run, "Другой клиент уже выполняет действие. Обновите /status."); }
        using (owner)
        {
            if (!fresh)
            {
                var current = store.Load(run.Id, includeClosed: true)!;
                if (current.Revision != run.Revision || current.ActiveToken != (requestId ?? run.ActiveToken))
                    return View(current, "Уже принято другое решение или изменился запрос. Показана актуальная версия.");
                run = current;
            }
            if (command == "/skill-builder" || run.Builder != null)
                return BuildSkill(run, input, command);
            if (fresh)
            {
                run.Request = input;
                // Редактирование настроек не должно менять условия уже согласованных этапов.
                run.ProjectPrompt = store.LoadProjectPrompt();
                run.Skills = catalog.Select(input);
                return await ExecuteAsync(run, "Новая задача", ct);
            }
            if (command == "/stop")
            {
                run.Token = NewId();
                run.Wait = WaitFor.Finished;
                run.LastDecision = "Задача остановлена пользователем.";
                store.Save(run, run.LastDecision);
                return View(run);
            }
            if (command == "/pause" && run.Wait != WaitFor.Paused)
            {
                run.BeforePause = run.Wait;
                run.Wait = WaitFor.Paused;
                run.Token = NewId();
                store.Save(run, "Пауза");
                return View(run);
            }
            if (run.Wait == WaitFor.Paused)
            {
                if (command != "/resume") return View(run);
                run.Wait = run.BeforePause;
                return await PublishAsync(run, "Возобновление", ct);
            }
            if ((run.Wait == WaitFor.Review && command is "/approve" or "/return" or "/edit") ||
                (run.Wait == WaitFor.Question && input.Length > 0))
            {
                // Only accept input for the persisted card. Recover a missing file from the
                // committed record. Incompatible checkpoints require a new request ID.
                try
                {
                    // Open interviews from before the Desktop edit form used a different hint.
                    await bridge.PauseAsync(run.Token, View(run).Text, ct, isReview: run.Wait == WaitFor.Review,
                        previousPrompt: run.Stage == 2 ? () => View(run, legacyInterview: true).Text : null);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or
                    System.Text.Json.JsonException or ArgumentException or KeyNotFoundException)
                {
                    await PublishAsync(run, "Повторный показ после повреждения контрольной точки", ct);
                    return View(run, "Контрольная точка повреждена. Запрос восстановлен из журнала. Повторите решение.");
                }
            }
            if (command == "/return")
            {
                var target = run.Step.Author;
                var args = arg.Split(' ', 2, StringSplitOptions.TrimEntries);
                if (int.TryParse(args[0], out int requested))
                {
                    target = requested;
                    arg = args.Length > 1 ? args[1] : "";
                }
                if (arg.Length == 0 || target < 1 || target > run.Stage)
                    return View(run, "Введите /return [номер этапа] и пояснение.");
                if (run.Wait is WaitFor.Question or WaitFor.Review)
                    await bridge.ResumeAsync(run.Token, input, ct);
                run.Feedback = arg + "\nПредыдущий вариант: " + run.Document(target);
                if (target == 2 && run.Interview != null)
                {
                    var prior = InterviewEngine.Restore(run.Interview);
                    if (prior.Current == null && arg.StartsWith("/edit ", StringComparison.Ordinal))
                    {
                        prior.Answer(arg);
                        run.Interview = prior.SaveState();
                    }
                    else if (prior.Current == null)
                    {
                        run.Interview = null;
                    }
                }
                run.Rewind(target);
                return await ExecuteAsync(run, $"Пользователь вернул на этап {target}: {arg}", ct);
            }
            if (command == "/retry" && (run.Wait is WaitFor.Running or WaitFor.Failed ||
                (run.Wait == WaitFor.Review && !run.Passed)))
            {
                if (run.Stage == 9 && run.Wait == WaitFor.Review) run.Observations = null;
                return await ExecuteAsync(run, "Повтор", ct);
            }

            if (run.Wait == WaitFor.Approval)
            {
                if (command == "/deny")
                {
                    run.Wait = WaitFor.Failed;
                    run.Error = "Инструмент отклонён. Верните задачу автору или повторите запрос разрешения.";
                    run.Token = NewId();
                    store.Save(run, "Инструмент отклонён");
                    return View(run);
                }
                if (command != "/allow") return View(run);
                return await ExecuteAsync(run, "Пользователь разрешил инструмент", ct, allowed: true);
            }
            if (run.Stage == 1 && run.Wait == WaitFor.Review && command is "/include" or "/exclude")
            {
                try
                {
                    var selectionRequest = run.Interview == null ? run.Request : InterviewEngine.Restore(run.Interview).MatchingText;
                    run.Skills = catalog.Select(selectionRequest, run.Skills, (command == "/include" ? "+" : "-") + arg);
                }
                catch (ArgumentException ex) { return View(run, ex.Message); }
                return await PublishAsync(run, "Изменён подбор навыков", ct);
            }
            if (run.Stage == 2 && (run.Wait == WaitFor.Question || command == "/edit" && run.Wait == WaitFor.Review))
            {
                if (input.Length == 0 || input.StartsWith('/') && command != "/edit") return View(run);
                var engine = InterviewEngine.Restore(run.Interview!);
                try { engine.Answer(input); }
                catch (ArgumentException ex) { return View(run, ex.Message); }
                await bridge.ResumeAsync(run.Token, input, ct);
                run.Interview = engine.SaveState();
                return await ExecuteAsync(run, "Ответ на вопрос", ct);
            }
            if (run.Wait != WaitFor.Review || command != "/approve" || !run.Passed)
                return View(run, "Выберите доступное действие. Текстовое сообщение не подтверждает переход.");

            await bridge.ResumeAsync(run.Token, input, ct);
            if (run.Stage == 9 && run.Baseline != workspace.Manifest())
                return View(run, "Файлы изменились после проверки. Верните работу на этап 8 для фиксации новой версии.");
            var approved = run.Stage;
            var next = StagePolicy.Advance(approved, true, run.Passed);
            run.LastDecision = $"Принята версия {run.Versions[approved]} этапа {approved}.";
            if (next > 9)
            {
                run.Wait = WaitFor.Finished;
                run.LastDecision = "Результат принят пользователем.";
                run.Token = NewId();
                store.Save(run, run.LastDecision);
                return View(run);
            }
            run.Stage = next;
            if (next == 2 && run.Interview != null)
            {
                var revised = InterviewEngine.Restore(run.Interview);
                revised.UpdateSkills(run.Skills!, run.Document(1));
                run.Interview = revised.SaveState();
            }
            if (next == 9) run.Observations = null;
            run.Feedback = null;
            return await ExecuteAsync(run, run.LastDecision, ct, approvedStage: approved);
        }
    }

    private WorkflowSnapshot BuildSkill(WorkflowRun run, string input, string command)
    {
        var builder = new SkillBuilderSession(catalog, run.Builder);
        if (builder.IsMenu && command == "роли")
        {
            var reference = RoleCatalog.Names.Select(role =>
            {
                var skill = RoleCatalog.Get(role);
                var heading = skill.IndexOf("# ", StringComparison.Ordinal);
                return role + "\n" + (heading == -1 ? skill : skill[heading..]);
            });
            return View(run, string.Join("\n\n", reference));
        }
        string text;
        try { text = command == "/skill-builder" ? builder.Prompt : builder.Submit(input); }
        catch (ArgumentException ex) { return View(run, ex.Message); }
        run.Builder = builder.IsFinished ? null : builder.SaveState();
        run.BuilderToken = builder.IsFinished ? null : NewId();
        if (builder.IsFinished && run.Request.Length == 0)
        {
            run.LastDecision = text;
            store.Save(run, "Конструктор навыков");
            return new(run.Id, run.ActiveToken, "Конструктор навыков", "interviewer", text, [], Completed: true, IsBuilder: true);
        }
        store.Save(run, "Конструктор навыков");
        return View(run, builder.IsFinished ? text : text == builder.Prompt ? null : text.Replace(builder.Prompt, "").Trim());
    }

    private async Task<WorkflowSnapshot> ExecuteAsync(WorkflowRun run, string action, CancellationToken ct, bool allowed = false, int? approvedStage = null)
    {
        run.Wait = WaitFor.Running;
        run.Token = NewId();
        run.Error = null;
        run.Passed = true;
        store.Save(run, action, approvedStage);
        try
        {
            await ProduceAsync(run, allowed, ct);
            run.Diagnostic = runner.Diagnostic;
            return await PublishAsync(run, "Результат этапа " + run.Stage, ct);
        }
        catch (Exception ex)
        {
            run.Wait = WaitFor.Failed;
            run.Error = ex is OperationCanceledException ? "Выполнение прервано." : ex.Message;
            run.Token = NewId();
            store.Save(run, "Выполнение прервано");
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            return View(run);
        }
    }

    private async Task<WorkflowSnapshot> PublishAsync(WorkflowRun run, string action, CancellationToken ct)
    {
        run.Token = NewId();
        if (run.Wait is WaitFor.Question or WaitFor.Review)
        {
            if (run.Wait == WaitFor.Review) run.Versions[run.Stage] = run.Revision + 1;
            await bridge.PauseAsync(run.Token, View(run).Text, ct, isReview: run.Wait == WaitFor.Review);
        }
        store.Save(run, action);
        return View(run);
    }
}
