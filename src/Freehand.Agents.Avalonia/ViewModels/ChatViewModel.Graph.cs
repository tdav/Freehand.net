using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Host;
using Freehand.Core.Designer;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Запуск графа дизайнера в чате: ход, вопросы узлов и итог.</summary>
public sealed partial class ChatViewModel
{
    /// <summary>Диалог доверия к графу проекта (подключается из <c>MainWindow</c>); без него такие графы не запускаются.</summary>
    public Func<GraphTrustPrompt, Task<bool>>? AskGraphTrustHandler { get; set; }

    /// <summary>
    /// Что в разделе «Агенты» не сохранено и мешает запустить граф по имени; пусто — ничего (подключается из
    /// <see cref="MainWindowViewModel"/>). Команда берёт файлы с диска, а человек видит в карточке свои правки.
    /// </summary>
    public Func<string, WorkflowGraph?, string>? UnsavedDesignHandler { get; set; }

    /// <summary>Команда <c>/имя задача</c>; <see langword="false"/> — графа с таким именем нет.</summary>
    private async Task<bool> TryRunGraphCommandAsync(FreehandRuntime host, string input)
    {
        // Задача графа обычно в несколько строк, поэтому имя кончается на любом пробельном символе, а не только на пробеле.
        var end = input.AsSpan().IndexOfAny(" \t\r\n");
        var name = (end < 0 ? input[1..] : input[1..end]).ToLowerInvariant();
        var task = end < 0 ? string.Empty : input[end..].Trim();
        var graph = WorkflowGraphStore.Discover(host.WorkingDirectory, host.HomeDirectory)
            .FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (this.UnsavedDesignHandler?.Invoke(name, graph) is { Length: > 0 } unsaved)
        {
            this.InputText = input;
            this.CaretIndex = input.Length;
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Граф не запущен",
                $"{unsaved} в разделе «Агенты»: запуск берёт сохранённое, а там есть правки. Затем отправьте команду ещё раз."));
            return true;
        }

        if (graph is null)
        {
            return false;
        }

        if (task.Length == 0)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, $"Граф {graph.Name}", $"Укажите задачу: /{graph.Name} <задача>"));
            return true;
        }

        // Доверие и схему проверяет сам запуск — тот же, что у кнопки «Запустить».
        await this.RunGraphAsync(graph, AgentStore.Discover(host.WorkingDirectory, host.HomeDirectory), task);
        return true;
    }

    /// <summary>Запускает граф: из раздела «Агенты» или командой <c>/имя задача</c>.</summary>
    public async Task RunGraphAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task)
    {
        if (this.runtime is not { } host)
        {
            return;
        }

        if (this.IsBusy)
        {
            // Раздел «Агенты» свою строку задачи уже очистил — возвращаем её командой, если поле ввода свободно.
            if (this.InputText.Length == 0)
            {
                this.InputText = $"/{graph.Name} {task}";
                this.CaretIndex = this.InputText.Length;
            }

            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Граф не запущен",
                $"Чат занят другой задачей. Дождитесь её конца или нажмите «Стоп», затем отправьте /{graph.Name} ещё раз."));
            return;
        }

        this.StopSpeech();
        host.UpdateCurrentSessionTitleIfDefault(task);
        this.AddMessage(new ChatMessageItem(ChatMessageKind.User, $"Граф /{graph.Name}", task));
        this.IsBusy = true;
        this.ActivityChanged?.Invoke($"Граф {graph.Name}…");

        // Один агент может стоять в нескольких узлах: тогда одного имени мало.
        string Label(string id)
        {
            var agent = graph.Nodes.First(n => n.Id == id).Agent;
            return graph.Nodes.Count(n => n.Agent == agent) > 1 ? $"{agent} ({id})" : agent;
        }

        var exhausted = new HashSet<string>(StringComparer.Ordinal);
        (string NodeId, string Report)? last = null;
        try
        {
            await foreach (var e in host.RunGraphAsync(graph, agents, task,
                (node, _, tool, arguments, token) => this.AskNodeApprovalAsync(Label(node), tool, arguments, token),
                CancellationToken.None,
                this.AskGraphTrustHandler,
                ev => this.dispatch(() =>
                {
                    // События хуков видны в правой панели, как и при обычном ходе.
                    if (ev is RuntimeNoticeEvent notice)
                    {
                        this.AddMessage(new ChatMessageItem(notice.IsError ? ChatMessageKind.Error : ChatMessageKind.System,
                            notice.IsError ? "Ошибка" : "Статус", notice.Message, isError: notice.IsError));
                    }
                })))
            {
                switch (e)
                {
                    case NodeStarted { NodeId: { } id } started:
                        this.ActivityChanged?.Invoke($"Граф {graph.Name}: {Label(id)}…");
                        this.AddMessage(new ChatMessageItem(ChatMessageKind.System,
                            $"▶ {Label(id)}" + (started.Attempt > 1 ? $" · попытка {started.Attempt}" : ""),
                            agents.FirstOrDefault(a => a.Name == started.Agent)?.Description is { Length: > 0 } about ? about : "Работает…"));
                        break;

                    case NodeCompleted { NodeId: { } id } completed:
                        if (exhausted.Contains(id))
                        {
                            last = (id, completed.Report);
                        }

                        this.AddMessage(new ChatMessageItem(ChatMessageKind.Thinking, $"Отчёт {Label(id)}", completed.Report));
                        break;

                    case EdgeFired fired:
                        if (fired.RepeatsLeft == 0)
                        {
                            exhausted.Add(fired.From);
                        }

                        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Связь сработала", $"{Label(fired.From)} → {Label(fired.To)}"
                            + (fired.RepeatsLeft is { } left ? $" · осталось повторов: {left}" : "")));
                        break;

                    case RunFinished finished:
                        this.ShowGraphResult(graph, finished, last, Label);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            var report = host.RecordError(ex, "RunGraph");
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Граф остановлен ошибкой", $"{ex.Message} [{report.ErrorId}]", isError: true));
        }
        finally
        {
            this.IsBusy = false;
            this.ActivityChanged?.Invoke("Готов");
            this.RuntimeStateChanged?.Invoke();
        }
    }

    private void ShowGraphResult(WorkflowGraph graph, RunFinished finished, (string NodeId, string Report)? last, Func<string, string> label)
    {
        // Отчёт узла, упёршегося в предел повторов, в итоги не входит, а нужен человеку больше всего.
        var results = finished.Status == GraphRunStatus.RepeatLimit && last is { } stuck && finished.Results.All(r => r.NodeId != stuck.NodeId)
            ? [.. finished.Results, stuck]
            : finished.Results;
        if (results.Count > 0)
        {
            var text = results.Count == 1
                ? results[0].Report
                : string.Join("\n\n", results.Select(r => $"### {label(r.NodeId)}\n\n{r.Report}"));
            var title = finished.Status == GraphRunStatus.Completed ? "Итог графа" : "Что успели";
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Assistant,
                $"{title} {graph.Name}" + (results.Count == 1 ? $" · {label(results[0].NodeId)}" : ""), text));
        }

        var (heading, hint) = finished.Status switch
        {
            GraphRunStatus.Completed => ("Готово", ""),
            GraphRunStatus.RepeatLimit => ("Предел повторов", "Задача не доведена до конца: уточните её или увеличьте предел на этой связи в разделе «Агенты»."),
            GraphRunStatus.Starved => ("Граф остановился раньше времени", "Условие одной из связей не сработало, и узел остался без входа. Проверьте условия связей."),
            GraphRunStatus.Cancelled => ("Запуск остановлен", ""),
            _ => ("Граф завершился ошибкой", ""),
        };
        var message = char.ToUpperInvariant(finished.Message[0]) + finished.Message[1..];
        var isError = finished.Status is not (GraphRunStatus.Completed or GraphRunStatus.Cancelled);
        this.AddMessage(new ChatMessageItem(isError ? ChatMessageKind.Error : ChatMessageKind.System, heading,
            (finished.Status == GraphRunStatus.Completed ? "✓ " : "") + message + (hint.Length > 0 ? "\n" + hint : ""), isError: isError));
    }

    /// <summary>
    /// Вопрос узла — та же карточка, что у основного агента. Приходит из чужого потока, у параллельных узлов — сразу несколько.
    /// Запуск остановлен — карточка уходит: ответ на неё уже ничего не изменил бы.
    /// </summary>
    private async Task<bool> AskNodeApprovalAsync(string node, string tool, string arguments, CancellationToken ct)
    {
        var (item, decision) = ChatMessageItem.CreateApprovalRequest(tool, arguments);
        item.Title = $"Узел {node} просит разрешение: {tool}";
        this.dispatch(() => this.AddMessage(item));
        try
        {
            return await decision.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            this.dispatch(() =>
            {
                var index = this.Messages.IndexOf(item);
                if (index >= 0)
                {
                    this.Messages[index] = new ChatMessageItem(ChatMessageKind.System, $"Вопрос узла {node} закрыт",
                        $"Запуск остановлен до ответа, действие «{tool}» не выполнено.");
                }
            });
            return false;
        }
    }
}
