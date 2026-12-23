using Freehand.Core.Workflows;

namespace Freehand.Agents.Host;

public sealed partial class WorkflowCoordinator
{
    private async Task ProduceAsync(WorkflowRun run, bool allowed, CancellationToken ct)
    {
        run.Wait = WaitFor.Review;
        switch (run.Stage)
        {
            case 1:
                run.Documents[1] = await AskAsync(run, "Сформулируй предварительный план. Укажи цель, границы, неопределённости и причины подбора навыков. Ничего не изменяй.", ct);
                break;
            case 2:
                await InterviewAsync(run, ct);
                break;
            case 3:
                run.Documents[3] = await AskAsync(run, "Проверь факты и риски, от которых зависят решения интервью.", ct);
                break;
            case 4:
                var spec = WorkflowDocument.Parse<Specification>(await AskAsync(run, """
                    Создай полную спецификацию. На каждое принятое решение дай проверяемое требование.
                    Свяжи decision с ключом интервью. Включи начальные условия и ограничения в expected.
                    {"requirements":[{"id":"Т01","decision":"ключ и решение","expected":"условия и результат",
                    "implementation":"компоненты и способ реализации","check":"действия проверки","evidence":"что фиксировать"}]}
                    """, ct));
                TraceabilityValidator.Validate(spec);
                run.Documents[4] = WorkflowDocument.Encode(spec);
                break;
            case 5:
            case 7:
            case 9:
                await VerifyAsync(run, allowed, ct);
                break;
            case 6:
                var plan = WorkflowDocument.Parse<ImplementationPlan>(await AskAsync(run, """
                    Построй подробный пошаговый план по проверенной спецификации. Для каждого отдельного действия
                    назови все разрешённые для записи относительные файлы (пустой список для чтения), зависимости
                    и приёмку. Если применимо, в check укажи точную команду dotnet test, dotnet build, npm test
                    или python -m pytest без аргументов. Иначе опиши конкретный способ проверки чтением.
                    {"tasks":[{"id":"Ш01","requirements":["Т01"],"dependsOn":[],"files":["src/File.cs"],
                    "action":"подробное действие","check":"способ проверки","expected":"наблюдение","onFailure":"действие"}]}
                    """, ct));
                TraceabilityValidator.Validate(plan, WorkflowDocument.Parse<Specification>(run.Document(4)));
                foreach (string path in plan.Tasks.SelectMany(t => t.Files)) workspace.Resolve(path);
                run.Documents[6] = WorkflowDocument.Encode(plan);
                break;
            case 8:
                await ImplementAsync(run, allowed, ct);
                break;
            default:
                throw new InvalidOperationException("Неизвестный этап.");
        }
    }

    private async Task InterviewAsync(WorkflowRun run, CancellationToken ct)
    {
        var interview = run.Interview == null
            ? InterviewEngine.Start(run.Request, run.Skills, run.Document(1)) : InterviewEngine.Restore(run.Interview);
        if (interview.Current != null)
        {
            var initial = interview.SaveState();
            bool Valid(string response) => InterviewEngine.Restore(initial).ApplyModel(response);
            // Repeated model proposals cannot reopen an answered topic. After the last invalid
            // proposal use the next question from the tree, subject to the same validation.
            var fallback = WorkflowDocument.Encode(new { next = interview.Current.Key, text = interview.Current.Text });
            var result = await AskAsync(run, interview.ModelPrompt(), ct, valid: Valid, fallbackQuestion: fallback);
            if (!interview.ApplyModel(result)) throw new InvalidDataException("Не удалось выбрать применимый вопрос.");
        }
        run.Interview = interview.SaveState();
        if (interview.Current != null)
        {
            run.Wait = WaitFor.Question;
            return;
        }

        var summary = interview.Summary();
        var skills = catalog.Select(interview.MatchingText, run.Skills);
        if (run.Skills != null && skills.SelectionChanged(run.Skills))
        {
            var reason = "\n\nУточнения изменили подбор. Сравните набор с предыдущим:\n" + run.Skills.Describe();
            run.Skills = skills;
            run.Stage = 1;
            run.Documents[1] += reason;
            return;
        }
        run.Documents[2] = summary;
    }

    private async Task ImplementAsync(WorkflowRun run, bool allowed, CancellationToken ct)
    {
        var plan = WorkflowDocument.Parse<ImplementationPlan>(run.Document(6));
        var limits = settings.Coordinator;
        var parallel = selection().ToEndpointProfile().IsLocalEndpoint ? limits.MaxConcurrentLocalRequests : limits.MaxConcurrentCloudRequests;
        if (run.Prepared == null)
        {
            // A waiting worker may need a second worker even when the model allows one
            // request at a time. The model coordinator enforces the actual endpoint limit.
            var prepared = await workspace.PrepareAsync(store, run, plan, Math.Max(2, parallel),
                async (work, overlay, token) =>
                {
                    var prompt = """
                        Выполни единственное поручение. Прочитай текущие файлы через read_file до изменения.
                        Учитывай уже подготовленные изменения зависимостей. Проверь inbox перед завершением.
                        Для согласования с работающим исполнителем пиши coder/ID. Верни итоговый текст
                        каждого изменённого файла полностью, только из files. Никаких удалений и команд.
                        Для поручения без правок changes должен быть пустым. Формат ответа
                        {"summary":"что сделано и как проверено","changes":[{"path":"путь","content":"весь текст"}]}
                        Поручение
                        """ + "\n" + WorkflowDocument.Encode(work);
                    var observed = new HashSet<string>(WorkflowWorkspace.Paths);
                    var result = WorkflowDocument.Parse<WorkResult>(await AskAsync(run, prompt, token, work: work, overlay: overlay, observed: observed));
                    foreach (var change in result.Changes)
                    {
                        var key = workspace.Key(change.Path);
                        if ((overlay.ContainsKey(key) || workspace.Version(key) != "-") && !observed.Contains(key))
                            throw new InvalidDataException($"Исполнитель {work.Id} не прочитал актуальную версию {key} перед заменой.");
                    }
                    return result;
                }, ct);
            run.Prepared = WorkflowDocument.Encode(prepared);
            run.Documents[8] = "Запись подготовленных файлов в проект\n" + run.Prepared;
            // A crash after the first write must reuse exactly this proposal.
            run.Wait = WaitFor.Running;
            store.Save(run, "Подготовлены изменения");
            run.Wait = WaitFor.Review;
        }
        var changes = WorkflowDocument.Parse<PreparedWork>(run.Prepared);
        if (changes.Files.Length > 0 && !settings.Harness.AutoApproveAllTools && !allowed)
        {
            run.Wait = WaitFor.Approval;
            return;
        }
        workspace.Apply(store, run, changes, ct);
        run.Baseline = workspace.Manifest();
        run.Documents[8] = string.Join('\n', changes.Summaries) + "\nВерсия " + run.Baseline + "\n" +
            string.Join('\n', changes.Files.Select(f => f.Path + " · " + workspace.Version(f.Path)));
    }

    private async Task VerifyAsync(WorkflowRun run, bool allowed, CancellationToken ct)
    {
        var goal = run.Stage switch
        {
            5 => "Сверь спецификацию с исходной задачей, решениями интервью и исследованием. Отметь пропуски и непроверяемые условия.",
            7 => "Сверь шаги плана с проверенной спецификацией. Проверь зависимости, достаточность, полномочия и возможность проверки.",
            _ => "Проверь общий результат по спецификации. Сам прочитай через read_file все файлы для шагов без запуска команды. Сверяй хэши с помощью file_hash. Учитывай вывод выполненных проверок, не доверяй утверждениям исполнителя."
        };
        if (run.Stage is 5 or 7)
            goal += " Объект проверки — документ, а не будущая программа. Для каждого требования укажи, " +
                "где зафиксированы решение и воспроизводимый критерий, сопоставь их с исходным документом. " +
                "Проверяй согласованность примеров и расчётов. Запуск программы и измерение интерфейса " +
                "относятся к этапу 9. Дочитай документы целиком через read_document с указанной позиции.";
        if (run.Stage == 9)
        {
            if (workspace.Manifest() != run.Baseline)
                throw new IOException("Версия проекта изменилась. Нужен возврат на этап 8 и новая общая версия.");
            var plan = WorkflowDocument.Parse<ImplementationPlan>(run.Document(6));
            var commands = plan.Tasks.Select(t => t.Check).Where(WorkflowWorkspace.Runnable).Distinct().ToArray();
            if (commands.Length > 0 && (run.VerificationStarted || !settings.Harness.AutoApproveAllTools)
                && !allowed && run.Observations == null)
            {
                run.Documents[9] = (run.VerificationStarted ? "Предыдущий запуск прерван без результата. Автоматический повтор отключён.\n" : "")
                    + "Запустить в отдельной временной копии проекта (код проекта выполняется с правами текущего пользователя):\n"
                    + string.Join("\n", commands);
                run.Wait = WaitFor.Approval;
                return;
            }
            if (run.Observations == null)
            {
                run.Wait = WaitFor.Running;
                if (commands.Length > 0)
                {
                    run.VerificationStarted = true;
                    store.Save(run, "Начат запуск проверок");
                }
                var evidence = await workspace.VerifyAsync(plan, run.Baseline!, ct);
                run.Observations = evidence.Output;
                run.TestsPassed = evidence.Passed;
                run.VerificationStarted = false;
                store.Save(run, "Получены наблюдения проверки");
                run.Wait = WaitFor.Review;
            }
            goal += "\nНиже наблюдения координатора по текущей проверке. Команды запускает Harness по разрешению " +
                "пользователя от имени верификатора. Оцени этот вывод как результат запуска в указанном окружении. " +
                "Отдельно укажи ограничения, если требование зависит от окружения или конкретного абсолютного пути.\n" +
                run.Observations;
        }
        var observed = new HashSet<string>(WorkflowWorkspace.Paths);
        var report = WorkflowDocument.Parse<VerificationReport>(await AskAsync(run, goal + """

            Верни краткий JSON. Для каждого ID требования укажи статус "Пройдено", "Нарушено" или "Не проверено".
            Пропущенное решение зафиксируй отдельным нарушением. Нельзя считать недоступную проверку успешной.
            {"checks":[{"id":"Т01","status":"Пройдено","expected":"критерий","actual":"наблюдение","evidence":"файл, вывод или ссылка на пункт"}]}
            """, ct, observed: observed));
        var spec = WorkflowDocument.Parse<Specification>(run.Document(4));
        var checks = report.Checks.ToList();
        foreach (var req in spec.Requirements.Where(r => !checks.Any(c => c.Id == r.Id)))
            checks.Add(new(req.Id, "Не проверено", req.Expected, "Нет наблюдения по требованию.", "Пропуск в отчёте"));
        if (run.Stage == 9)
        {
            var plan = WorkflowDocument.Parse<ImplementationPlan>(run.Document(6));
            foreach (var task in plan.Tasks)
            {
                var missing = task.Files.Select(workspace.Key).Where(file => !observed.Contains(file)).ToList();
                if (WorkflowWorkspace.Runnable(task.Check))
                {
                    if (run.TestsPassed) continue;
                    checks.Add(new(task.Id, "Нарушено", task.Expected, "Проверка командой завершилась с ошибкой.", task.Check));
                }
                else if (missing.Count > 0)
                    checks.Add(new(task.Id, "Не проверено", task.Expected, "Не прочитаны файлы шага.", string.Join(", ", missing)));
            }
            if (workspace.Manifest() != run.Baseline)
                checks.Add(new("Версия", "Не проверено", run.Baseline!, "Проект изменён во время проверки.", "Верните на этап 8."));
        }
        report = new(checks.ToArray());
        run.Passed &= TraceabilityValidator.Passed(report, spec);
        run.Documents[run.Stage] = WorkflowDocument.Encode(report) + (run.Stage == 9
            ? "\nВерсия " + run.Baseline + "\n" + run.Observations : "");
    }
}
