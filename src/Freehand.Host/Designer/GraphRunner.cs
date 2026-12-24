using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Freehand.Core.Designer;
using Microsoft.Agents.AI.Workflows;

namespace Freehand.Agents.Host;

/// <summary>
/// Исполняет граф дизайнера на Agent Framework Workflows. Движок теряет сообщения, итоги и отмену молча, поэтому
/// события, итоги и причина остановки живут в состоянии запуска, а от движка нужны только доставка и шаги.
/// </summary>
/// <param name="invoke">Запуск агента узла.</param>
/// <param name="reportMaxChars">До скольких символов усекается каждый отчёт на входе узла.</param>
/// <param name="validation">
/// Окружение проверки схемы; не передано — строгое: Hyperlight считается выключенным, занятых имён нет.
/// </param>
public sealed class GraphRunner(NodeInvoker invoke, int reportMaxChars, GraphValidationContext? validation = null)
{
    /// <summary>
    /// Запускает граф. Отмена, ошибка узла и отказ движка наружу исключением не выходят — только статусом
    /// последнего события. Оно приходит, когда остановились все узлы: узел, не слушающий токен, его задержит.
    /// </summary>
    public async IAsyncEnumerable<GraphRunEvent> RunAsync(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var issues = GraphValidator.Validate(graph, agents, validation ?? new GraphValidationContext(false, new HashSet<string>()));
        if (issues.Count > 0)
        {
            yield return new RunFinished(GraphRunStatus.NodeFailed, "Граф не запущен: " + string.Join("; ", issues.Select(i => i.Message)), []);
            yield break;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new Run(invoke, reportMaxChars, graph, agents, task, stop, ct);
        var work = Task.Run(run.ExecuteAsync, CancellationToken.None);
        try
        {
            // Без токена: после отмены отсюда ещё должен прийти RunFinished.
            await foreach (var e in run.Events.Reader.ReadAllAsync(CancellationToken.None))
            {
                yield return e;
            }
        }
        finally
        {
            // Читатель мог бросить перебор на середине — узлы не должны работать без него.
            await stop.CancelAsync();
            await work;
        }
    }

    /// <summary>Отчёт в пути; <paramref name="From"/> пуст — приказ узлу начать без ожидания входов.</summary>
    private sealed record NodeMessage(string? From, string Report);

    /// <summary>Состояние узла между его запусками. Доступ — под замком <see cref="Run"/>.</summary>
    private sealed class NodeState(GraphNode node, AgentDefinition agent, IReadOnlyList<string> awaited)
    {
        public GraphNode Node => node;
        public AgentDefinition Agent => agent;

        /// <summary>Отправители, которых узел ждёт: связи без условия и без предела повторов.</summary>
        public IReadOnlyList<string> Awaited => awaited;

        /// <summary>Последний доставленный отчёт каждого отправителя за весь запуск.</summary>
        public Dictionary<string, string> Delivered { get; } = new(StringComparer.Ordinal);

        /// <summary>Кто из <see cref="Awaited"/> прислал отчёт после последней работы узла.</summary>
        public HashSet<string> Fresh { get; } = new(StringComparer.Ordinal);

        /// <summary>После последней работы узла пришёл отчёт по условной связи или по возврату.</summary>
        public bool Triggered { get; set; }

        /// <summary>Начать, не дожидаясь входов.</summary>
        public bool Forced { get; set; }

        public int Attempt { get; set; }
        public string? OwnReport { get; set; }

        /// <summary>Узел что-то получил, но ещё не отработал.</summary>
        public bool Waiting => this.Fresh.Count > 0 || this.Triggered;

        public string Label => $"{agent.Name} ({node.Id})";
    }

    /// <summary>Один запуск графа.</summary>
    private sealed class Run(NodeInvoker invoke, int reportMaxChars, WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, string task,
        CancellationTokenSource stop, CancellationToken callerToken)
    {
        private const string CancelledMessage = "Запуск графа отменён";

        // Получатели одного шага идут одновременно: всё изменяемое ниже — под этим замком.
        private readonly Lock gate = new();
        private readonly Dictionary<string, NodeState> nodes = graph.Nodes.ToDictionary(
            n => n.Id,
            n => new NodeState(n, agents.First(a => a.Name == n.Agent),
                [.. graph.Edges.Where(e => e.To == n.Id && e.Condition is null && e.MaxRepeats is null).Select(e => e.From)]),
            StringComparer.Ordinal);
        private readonly int[] passes = new int[graph.Edges.Count];
        private readonly HashSet<(string? From, string To)> inFlight = [];
        private readonly List<(string NodeId, string Report)> results = [];
        private (GraphRunStatus Status, string Message)? outcome;

        public Channel<GraphRunEvent> Events { get; } = Channel.CreateUnbounded<GraphRunEvent>();

        /// <summary>Исполняет граф до конца; не бросает, последним событием пишет <see cref="RunFinished"/>.</summary>
        public async Task ExecuteAsync()
        {
            try
            {
                var next = GraphValidator.StartNodeId(graph);
                while (next is not null && !stop.IsCancellationRequested)
                {
                    var executors = graph.Nodes.ToDictionary(n => n.Id, n => new NodeExecutor(n.Id, this), StringComparer.Ordinal);
                    var builder = new WorkflowBuilder(executors[next]);
                    foreach (var edge in graph.Edges)
                    {
                        builder.AddEdge(executors[edge.From], executors[edge.To]);
                    }

                    this.inFlight.Add((null, next));

                    // Со второго круга начальным становится ждущий узел, и узлы выше него недостижимы — это не ошибка.
                    await using (var run = await InProcessExecution.OffThread.RunStreamingAsync(
                        builder.Build(validateOrphans: false), new NodeMessage(null, "")))
                    {
                        await foreach (var e in run.WatchStreamAsync(stop.Token))
                        {
                            if (e is WorkflowErrorEvent error)
                            {
                                this.Finish(GraphRunStatus.NodeFailed, $"Ошибка движка графа: {error.Exception?.GetBaseException().Message}");
                            }
                        }
                    }

                    // DisposeAsync дождался узлов: граф затих.
                    if (!stop.IsCancellationRequested && this.inFlight.Count > 0)
                    {
                        this.Finish(GraphRunStatus.NodeFailed, "Движок графа не доставил сообщение: "
                            + string.Join(", ", this.inFlight.Select(m => $"{m.From ?? "запуск"} → {m.To}")));
                    }

                    // Узел ждёт свежих отчётов, а новых уже не будет: если каждый отправитель хоть раз отчитался,
                    // работаем с последними известными. По одному — его отчёт может оказаться свежим для следующего.
                    next = graph.Nodes.Select(n => this.nodes[n.Id])
                        .FirstOrDefault(n => n.Waiting && n.Awaited.All(n.Delivered.ContainsKey))?.Node.Id;
                }
            }
            catch (Exception e)
            {
                this.Finish(GraphRunStatus.NodeFailed, $"Ошибка движка графа: {e.Message}");
            }
            finally
            {
                lock (this.gate)
                {
                    var starved = this.nodes.Values.Where(n => n.Waiting).ToList();
                    var (status, message) = this.outcome
                        ?? (callerToken.IsCancellationRequested ? (GraphRunStatus.Cancelled, CancelledMessage)
                        : starved.Count > 0 ? (GraphRunStatus.Starved, string.Join("; ", starved.Select(n =>
                            $"узел {n.Label} не дождался отчёта от {string.Join(", ", n.Awaited.Where(from => !n.Delivered.ContainsKey(from)).Select(from => this.nodes[from].Label))}")))
                        : (GraphRunStatus.Completed, $"Граф «{graph.Name}» отработал"));
                    this.Events.Writer.TryWrite(new RunFinished(status, message, [.. this.results]));
                    this.Events.Writer.Complete();
                }
            }
        }

        /// <summary>Доставлен один отчёт или приказ начать.</summary>
        private void Receive(string id, NodeMessage message)
        {
            lock (this.gate)
            {
                var state = this.nodes[id];
                this.inFlight.Remove((message.From, id));
                if (message.From is null)
                {
                    state.Forced = true;
                    return;
                }

                state.Delivered[message.From] = message.Report;
                if (state.Awaited.Contains(message.From))
                {
                    state.Fresh.Add(message.From);
                }
                else
                {
                    state.Triggered = true;
                }
            }
        }

        /// <summary>Все отчёты шага доставлены: если входы собраны, работает агент, и его отчёт уходит по сработавшим связям.</summary>
        private async ValueTask WorkAsync(string id, IWorkflowContext context, CancellationToken engineToken)
        {
            var state = this.nodes[id];
            try
            {
                var input = new StringBuilder("## Задача\n\n").Append(task);
                lock (this.gate)
                {
                    // Готов, если свежие отчёты есть от всех ожидаемых либо сработал возврат или условие, а ожидаемые
                    // уже отчитались раньше. Свежих только часть — ждём остальных.
                    var ready = state.Forced || (state.Waiting && (state.Fresh.Count == state.Awaited.Count
                        || (state.Fresh.Count == 0 && state.Awaited.All(state.Delivered.ContainsKey))));
                    if (!ready || stop.IsCancellationRequested)
                    {
                        return;
                    }

                    state.Fresh.Clear();
                    state.Triggered = state.Forced = false;
                    state.Attempt++;

                    var parts = graph.Edges.Where(e => e.To == id && state.Delivered.ContainsKey(e.From))
                        .Select(e => (Title: $"Отчёт агента {this.nodes[e.From].Label}", Report: state.Delivered[e.From]));
                    if (state.OwnReport is not null)
                    {
                        parts = parts.Append(("Твой предыдущий отчёт", state.OwnReport));
                    }

                    foreach (var (title, text) in parts)
                    {
                        input.Append($"\n\n## {title}\n\n")
                            .Append(text.Length <= reportMaxChars ? text : text[..reportMaxChars] + "\n…[усечено]");
                    }
                }

                // Токен — свой, а не движка: движок отменяет исполнителей не всегда и не сразу.
                this.Events.Writer.TryWrite(new NodeStarted(id, state.Agent.Name, state.Attempt));
                var report = await invoke(state.Node, state.Agent, input.ToString(), stop.Token);
                this.Events.Writer.TryWrite(new NodeCompleted(id, report));

                var targets = new List<string>();
                lock (this.gate)
                {
                    state.OwnReport = report;
                    if (stop.IsCancellationRequested)
                    {
                        return;
                    }

                    var fired = Enumerable.Range(0, graph.Edges.Count).Where(i => graph.Edges[i].From == id && graph.Edges[i].Condition switch
                    {
                        null => true,
                        { Kind: EdgeConditionKind.Contains } c => report.Contains(c.Text, StringComparison.OrdinalIgnoreCase),
                        var c => !report.Contains(c.Text, StringComparison.OrdinalIgnoreCase),
                    }).ToList();

                    // Итог прошлого прохода устарел: узел отработал заново.
                    this.results.RemoveAll(r => r.NodeId == id);
                    if (fired.Count == 0)
                    {
                        this.results.Add((id, report));
                    }

                    // Предел — до рассылки: запуск останавливается целиком, остальные связи узла уже не срабатывают.
                    var exhausted = fired.FindIndex(i => this.passes[i] >= graph.Edges[i].MaxRepeats);
                    if (exhausted >= 0)
                    {
                        var edge = graph.Edges[fired[exhausted]];
                        this.Finish(GraphRunStatus.RepeatLimit,
                            $"Связь {state.Label} → {this.nodes[edge.To].Label} исчерпала предел повторов: {edge.MaxRepeats}");
                        return;
                    }

                    foreach (var i in fired)
                    {
                        var edge = graph.Edges[i];
                        this.passes[i]++;
                        this.inFlight.Add((id, edge.To));
                        targets.Add(edge.To);
                        this.Events.Writer.TryWrite(new EdgeFired(id, edge.To, edge.MaxRepeats - this.passes[i]));
                    }
                }

                foreach (var to in targets)
                {
                    await context.SendMessageAsync(new NodeMessage(id, report), to, engineToken);
                }
            }
            catch (Exception e)
            {
                // Из этого места движок сообщил бы об ошибке без id узла, поэтому ловим сами.
                this.Finish(GraphRunStatus.NodeFailed, $"Узел {state.Label} завершился ошибкой: {e.Message}");
            }
        }

        /// <summary>
        /// Останавливает запуск. Побеждает первая причина: ошибки соседей, прерванных этой остановкой, её не затирают.
        /// </summary>
        private void Finish(GraphRunStatus status, string message)
        {
            lock (this.gate)
            {
                this.outcome ??= callerToken.IsCancellationRequested ? (GraphRunStatus.Cancelled, CancelledMessage) : (status, message);
            }

            // Не Cancel(): обработчики отмены чужие, их нельзя выполнять под замком и в потоке узла.
            _ = stop.CancelAsync();
        }

        /// <summary>Узел графа для движка.</summary>
        private sealed class NodeExecutor(string id, Run run) : Executor<NodeMessage>(id)
        {
            protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
                base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeMessage>();

            public override ValueTask HandleAsync(NodeMessage message, IWorkflowContext context, CancellationToken cancellationToken = default)
            {
                run.Receive(this.Id, message);
                return ValueTask.CompletedTask;
            }

            protected override ValueTask OnMessageDeliveryFinishedAsync(IWorkflowContext context, CancellationToken cancellationToken = default) =>
                run.WorkAsync(this.Id, context, cancellationToken);
        }
    }
}
