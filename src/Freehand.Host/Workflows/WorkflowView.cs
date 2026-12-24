using Freehand.Core.Workflows;

namespace Freehand.Agents.Host;

public sealed record WorkflowHistoryEntry(DateTime Time, string? Answer, WorkflowSnapshot? Stage);

public sealed partial class WorkflowCoordinator
{
    /// <summary>Восстанавливает только отображаемые данные. Права на действия есть только у Current.</summary>
    public IEnumerable<WorkflowHistoryEntry> ReadChatHistory(WorkflowSnapshot? current)
    {
        if (!Enabled) yield break;
        var answerCounts = new Dictionary<string, int>();
        var seen = new HashSet<(string Run, string Token)>();
        foreach (var (time, action, run) in store.ChatEvents(session, current?.RunId))
        {
            if (action == "Новая задача")
                yield return new(time, run.Request, null);

            if (run.Stage == 2 && run.Interview is not null)
            {
                var answers = InterviewEngine.Restore(run.Interview).Decisions.History;
                if (action == "Ответ на вопрос" && answerCounts.TryGetValue(run.Id, out var count))
                {
                    var values = answers.Skip(count).Select(a => a.Value);
                    var answer = string.Join("\n", values);
                    if (answer.Length != 0) yield return new(time, answer, null);
                }
                answerCounts[run.Id] = answers.Count;
            }
            if (run.Wait == WaitFor.Running || run.Builder != null || run.Request.Length == 0 ||
                (run.Id == current?.RunId && run.ActiveToken == current.RequestId) ||
                !seen.Add((run.Id, run.ActiveToken))) continue;

            var stage = View(run) with { Completed = true, Options = [], EditableAnswers = null };
            yield return new(time, null, stage);
        }
    }

    private WorkflowSnapshot View(WorkflowRun run, string? notice = null, bool legacyInterview = false)
    {
        var step = run.Step;
        var choices = new List<WorkflowChoice>();
        InterviewEngine? interview = null;
        string prefix = string.IsNullOrEmpty(notice) ? "" : notice + "\n\n";
        string content;
        if (run.Builder != null)
        {
            var builder = new SkillBuilderSession(catalog, run.Builder);
            if (builder.IsMenu)
            {
                choices.Add(new("Новое направление", "новое"));
                choices.Add(new("Встроенные навыки", "роли"));
                foreach (var (i, entry) in builder.Entries.Index())
                {
                    choices.Add(new("Изменить · " + entry.Direction.Name, $"изменить {i + 1}"));
                    var toggle = entry.Enabled ? "выключить" : "включить";
                    choices.Add(new($"{toggle} · {entry.Direction.Name}", $"{toggle} {i + 1}"));
                }
            }
            else
            {
                if (builder.Current == null) choices.Add(new("Сохранить направление", "сохранить"));
                else if (!builder.Current.Multiple)
                    choices.AddRange(builder.Current.Options.Select((label, i) => new WorkflowChoice(label, (i + 1).ToString())));
                else if (builder.Current.Key == "roles") choices.Add(new("Все роли", "все"));
                choices.Add(new("Назад", "назад"));
                choices.Add(new("Изменить ответ", "/edit "));
            }
            choices.Add(new("Закрыть", "/cancel"));
            return new(run.Id, run.ActiveToken, "Конструктор навыков", "interviewer", prefix + builder.Prompt, choices,
                IsBuilder: true, DisplayText: prefix + builder.DisplayText.TrimEnd(),
                SpeechText: builder.IsMenu ? null : builder.DisplayText.TrimEnd(),
                IsQuestion: !builder.IsMenu && builder.Current != null);
        }

        switch (run.Wait)
        {
            case WaitFor.Question:
                interview = InterviewEngine.Restore(run.Interview!);
                content = interview.Prompt;
                if (legacyInterview)
                    content = content.Replace("Ответьте своими словами без команды.",
                        "Ответьте своими словами. Для исправления используйте /edit ключ новый ответ.");
                if (interview.Current is { Multiple: false } current)
                    choices.AddRange(current.Options.Select((text, i) => new WorkflowChoice(text, (i + 1).ToString())));
                break;
            case WaitFor.Review:
                content = DisplayDocument(run);
                if (run.Stage == 1)
                {
                    content += "\n\n" + run.Skills!.Describe();
                    foreach (var (i, item) in run.Skills.Choices.Index())
                    {
                        var command = item.Selected ? "/exclude" : "/include";
                        choices.Add(new($"{(item.Selected ? "Исключить" : "Добавить")} {item.Direction.Name}", $"{command} {i + 1}"));
                    }
                }
                if (run.Passed)
                {
                    var next = run.Stage == 9 ? "Принять результат" : "Далее · " + StagePolicy.At(run.Stage + 1).Name;
                    choices.Insert(0, new(next, "/approve"));
                }
                else
                {
                    content += "\n\nОбязательная проверка не пройдена. Верните работу автору или повторите проверку.";
                    choices.Add(new("Повторить", "/retry"));
                }
                choices.Add(new("На доработку", "/return "));
                if (run.Stage == 2) interview = InterviewEngine.Restore(run.Interview!);
                break;
            case WaitFor.Approval:
                content = "Разрешение инструмента · отдельное действие\n" + run.Document(run.Stage);
                choices.Add(new("Разрешить", "/allow"));
                choices.Add(new("Отклонить", "/deny"));
                break;
            case WaitFor.Paused:
                content = "Задача приостановлена.";
                choices.Add(new("Продолжить", "/resume"));
                break;
            case WaitFor.Finished:
                content = run.LastDecision ?? "";
                break;
            default:
                content = run.Error ?? "Выполнение начато. После прерывания можно повторить незавершённый шаг.";
                choices.Add(new("Повторить", "/retry"));
                choices.Add(new("На доработку", "/return "));
                break;
        }
        var display = prefix + content;
        var speech = run.Wait switch
        {
            WaitFor.Question => interview?.Current?.Format(),
            WaitFor.Review => content,
            _ => null
        };
        WorkflowAnswer[]? editable = null;
        if (interview != null)
        {
            editable = interview.Decisions.Answers.Values
                .Where(a => a.Key != "goal" || a.Source != "исходный запрос")
                .Select(a => new WorkflowAnswer(a.Key,
                    interview.Decisions.Graph.Nodes.Single(n => n.Key == a.Key).Text, a.Value)).ToArray();
            if (legacyInterview) choices.Add(new("Изменить ответ", "/edit "));
            else if (editable.Length > 0)
            {
                choices.Add(new("Исправить прежний ответ", "/edit "));
                content += $"\nДля правки используйте /edit ключ новый ответ. Доступные ключи — {string.Join(", ", editable.Select(a => a.Key))}.";
            }
        }
        if (run.Wait != WaitFor.Finished)
        {
            choices.Add(new("Остановить", "/stop"));
            content += "\n\n" + string.Join("   ", choices.Select(c => c.Command + " · " + c.Label));
            if (!string.IsNullOrWhiteSpace(run.Diagnostic))
            {
                var usage = "\n" + run.Diagnostic.Split('\n')[0].TrimEnd();
                content += usage;
                display += "\n" + usage;
            }
        }
        return new(run.Id, run.ActiveToken, $"{run.Stage}/9 · {step.Name}", step.Role,
            (prefix + content).Trim(), choices, run.Wait == WaitFor.Finished, StageNumber: run.Stage, DisplayText: display.Trim(),
            EditableAnswers: editable, SpeechText: speech, IsQuestion: run.Wait == WaitFor.Question);
    }

    // Keep the persisted JSON for the next role. The review card is for people.
    private static string DisplayDocument(WorkflowRun run)
    {
        var document = run.Document(run.Stage);
        return run.Stage switch
        {
            4 => string.Join("\n\n", WorkflowDocument.Parse<Specification>(document).Requirements.Select(r =>
                $"{r.Id} · {r.Decision}\nРезультат — {r.Expected}\nРеализация — {r.Implementation}\nПроверка — {r.Check}\nДоказательство — {r.Evidence}")),
            6 => string.Join("\n\n", WorkflowDocument.Parse<ImplementationPlan>(document).Tasks.Select(t =>
                $"{t.Id} · {string.Join(", ", t.Requirements)} · {t.Action}\n" +
                (t.DependsOn.Length == 0 ? "Без зависимостей" : "После " + string.Join(", ", t.DependsOn)) +
                (t.Files.Length == 0 ? " · чтение" : "\nФайлы — " + string.Join(", ", t.Files)) +
                $"\nПроверка — {t.Check}\nОжидается — {t.Expected}\nПри ошибке — {t.OnFailure}")),
            5 or 7 or 9 => DisplayReport(document),
            _ => document
        };
    }

    private static string DisplayReport(string document)
    {
        var split = document.IndexOf("\nВерсия ", StringComparison.Ordinal);
        var report = WorkflowDocument.Parse<VerificationReport>(split < 0 ? document : document[..split]);
        return string.Join("\n\n", report.Checks.Select(c =>
            $"{c.Id} · {c.Status}\nОжидалось — {c.Expected}\nПолучено — {c.Actual}\nДоказательство — {c.Evidence}"))
            + (split < 0 ? "" : document[split..]);
    }
}
