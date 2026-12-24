using System.Collections.Concurrent;
using Freehand.Agents.Host;
using Freehand.Core.Designer;
using Xunit;

namespace Freehand.Tests.Designer;

/// <summary>Исполнение графа с подставным агентом узла: связи, ожидание входов, возвраты и все способы закончить запуск.</summary>
public sealed class GraphRunnerTests
{
    /// <summary>Зависший запуск должен уронить тест, а не повесить прогон.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Входы, с которыми запускались узлы, по порядку.</summary>
    private readonly ConcurrentQueue<(string Node, string Input)> inputs = new();

    /// <summary>Граф, где агент узла <c>n</c> называется <c>agent-n</c>.</summary>
    private static WorkflowGraph Graph(string nodes, params GraphEdge[] edges) =>
        new("g", [.. nodes.Select(n => new GraphNode(n.ToString(), $"agent-{n}", 0, 0))], edges);

    /// <summary>Граф спецификации: researcher → coder → reviewer, возврат к coder, пока нет APPROVED.</summary>
    private static WorkflowGraph Loop(int maxRepeats = 3) => Graph("abc",
        new("a", "b"), new("b", "c"), new("c", "b", new(EdgeConditionKind.NotContains, "APPROVED"), maxRepeats));

    /// <summary>
    /// Запускает граф и проверяет общее обещание: ровно один <see cref="RunFinished"/>, и он последний.
    /// Узел без своей функции отвечает «отчёт-узел».
    /// </summary>
    private async Task<(List<GraphRunEvent> Events, RunFinished End)> RunAsync(WorkflowGraph graph,
        Dictionary<string, Func<string, CancellationToken, Task<string>>>? work = null, int maxChars = 8_000, CancellationTokenSource? cancel = null)
    {
        var agents = graph.Nodes.Select(n => n.Agent).Distinct().Select(name =>
            new AgentDefinition(name, "описание", "промпт", [], null, [], AgentApproval.Auto, [], [])).ToList();
        var runner = new GraphRunner((node, agent, input, token) =>
        {
            Assert.Equal(node.Agent, agent.Name);
            this.inputs.Enqueue((node.Id, input));
            return work?.GetValueOrDefault(node.Id) is { } f ? f(input, token) : Task.FromResult($"отчёт-{node.Id}");
        }, maxChars);

        var events = new List<GraphRunEvent>();
        async Task readAsync()
        {
            await foreach (var e in runner.RunAsync(graph, agents, "ЗАДАЧА", cancel?.Token ?? CancellationToken.None))
            {
                events.Add(e);
            }
        }

        await readAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

        var end = Assert.Single(events.OfType<RunFinished>());
        Assert.Same(end, events[^1]);
        return (events, end);
    }

    /// <summary>Узел отвечает по очереди заданными отчётами; последний повторяется.</summary>
    private static Func<string, CancellationToken, Task<string>> Says(params string[] reports)
    {
        var call = 0;
        return (_, _) => Task.FromResult(reports[Math.Min(call++, reports.Length - 1)]);
    }

    private string[] InputsOf(string node) => [.. this.inputs.Where(i => i.Node == node).Select(i => i.Input)];

    [Fact]
    public async Task Linear_PassesReports()
    {
        var (events, end) = await RunAsync(Graph("abc", new("a", "b"), new("b", "c")));

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("c", "отчёт-c")], end.Results);
        var input = Assert.Single(InputsOf("b"));
        Assert.Contains("ЗАДАЧА", input);
        Assert.Contains("agent-a (a)\n\nотчёт-a", input);
        Assert.Equal(
            [
                new NodeStarted("a", "agent-a", 1), new NodeCompleted("a", "отчёт-a"), new EdgeFired("a", "b", null),
                new NodeStarted("b", "agent-b", 1), new NodeCompleted("b", "отчёт-b"), new EdgeFired("b", "c", null),
                new NodeStarted("c", "agent-c", 1), new NodeCompleted("c", "отчёт-c"),
            ],
            events[..^1]);
    }

    [Fact]
    public async Task SingleNode_ReportIsResult()
    {
        var (_, end) = await RunAsync(Graph("a"));

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("a", "отчёт-a")], end.Results);
    }

    [Fact]
    public async Task LongReport_TruncatedForNextNode()
    {
        var report = new string('я', 50_000);
        var (events, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b")), new() { ["a"] = Says(report) }, maxChars: 1_000);

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        var input = Assert.Single(InputsOf("b"));
        Assert.InRange(input.Length, 1_000, 1_200);
        Assert.Contains("[усечено]", input);
        Assert.Equal(report, events.OfType<NodeCompleted>().First().Report);
    }

    [Fact]
    public async Task InvalidGraph_FinishesWithoutRunningNodes()
    {
        var (events, end) = await RunAsync(Graph("ab"));

        Assert.Single(events);
        Assert.Equal(GraphRunStatus.NodeFailed, end.Status);
        Assert.Contains("Начальных узлов несколько: a, b", end.Message);
        Assert.Empty(this.inputs);
    }

    /// <summary>
    /// Связь без ребра и узел, не объявленный источником итога, движок теряет молча. В графе спецификации
    /// проверяется каждая связь, а итогом по очереди становится каждый узел.
    /// </summary>
    [Theory]
    [InlineData("a", "a")]
    [InlineData("b", "a b")]
    [InlineData("c", "a b c b c")]
    public async Task AllTargetsHaveEdges_AllNodesInOutput(string last, string order)
    {
        var graph = Loop();
        if (last != "c")
        {
            // Чтобы граф закончился раньше, прямым связям нужно условие.
            graph = graph with { Edges = [.. graph.Edges.Select(e => e.From == last ? e with { Condition = new(EdgeConditionKind.Contains, "ДАЛЬШЕ") } : e)] };
        }

        var (events, end) = await RunAsync(graph, new() { ["c"] = Says("плохо", "APPROVED") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal(last, Assert.Single(end.Results).NodeId);
        Assert.Equal(order, string.Join(' ', events.OfType<NodeCompleted>().Select(e => e.NodeId)));
    }

    [Fact]
    public async Task Contains_FiresCaseInsensitive()
    {
        var (events, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b", new(EdgeConditionKind.Contains, "готово"))),
            new() { ["a"] = Says("Всё ГОТОВО.") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("b", "отчёт-b")], end.Results);
        Assert.Equal(new EdgeFired("a", "b", null), Assert.Single(events.OfType<EdgeFired>()));
    }

    [Theory]
    [InlineData("итог: approved", "a")]
    [InlineData("итог: замечания", "b")]
    public async Task NotContains_SkipsWhenPresent(string report, string last)
    {
        var (_, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b", new(EdgeConditionKind.NotContains, "APPROVED"))),
            new() { ["a"] = Says(report) });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal(last, Assert.Single(end.Results).NodeId);
    }

    [Fact]
    public async Task NoEdgeFired_ReportIsResult()
    {
        var (events, end) = await RunAsync(Graph("abc",
            new("a", "b", new(EdgeConditionKind.Contains, "X")), new("a", "c", new(EdgeConditionKind.Contains, "Y"))));

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("a", "отчёт-a")], end.Results);
        Assert.Empty(events.OfType<EdgeFired>());
    }

    [Theory]
    [InlineData("ok done", "b")]
    [InlineData("fail", "a")]
    [InlineData("O", "a")]
    public async Task ConditionOperandsNotSwapped(string report, string last)
    {
        var (_, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b", new(EdgeConditionKind.Contains, "OK"))),
            new() { ["a"] = Says(report) });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal(last, Assert.Single(end.Results).NodeId);
    }

    [Fact]
    public async Task FanOut_BothRecipientsRun()
    {
        // Каждый ждёт начала другого: по очереди они бы не закончили.
        var b = new TaskCompletionSource();
        var c = new TaskCompletionSource();
        var (_, end) = await RunAsync(Graph("abc", new("a", "b"), new("a", "c")), new()
        {
            ["b"] = async (_, ct) => { b.SetResult(); await c.Task.WaitAsync(ct); return "из b"; },
            ["c"] = async (_, ct) => { c.SetResult(); await b.Task.WaitAsync(ct); return "из c"; },
        });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("b", "из b"), ("c", "из c")], end.Results.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // ветви разной длины: отчёты приходят на разных шагах
    public async Task Join_WaitsForAllUnconditionalInputs(bool uneven)
    {
        var graph = uneven
            ? Graph("abced", new("a", "b"), new("a", "c"), new("c", "e"), new("b", "d"), new("e", "d"))
            : Graph("abcd", new("a", "b"), new("a", "c"), new("b", "d"), new("c", "d"));
        var (_, end) = await RunAsync(graph);

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("d", "отчёт-d")], end.Results);
        var input = Assert.Single(InputsOf("d"));
        var other = uneven ? "e" : "c";
        Assert.Contains("agent-b (b)\n\nотчёт-b", input);
        Assert.Contains($"agent-{other} ({other})\n\nотчёт-{other}", input);
    }

    [Fact]
    public async Task Join_Starved_WhenSourceSkipped()
    {
        // c не запускается, а f отрабатывает: его итог не должен пропасть.
        var (_, end) = await RunAsync(Graph("abcdf",
            new("a", "b"), new("a", "c", new(EdgeConditionKind.Contains, "НИКОГДА")), new("b", "d"), new("c", "d"), new("a", "f")));

        Assert.Equal(GraphRunStatus.Starved, end.Status);
        Assert.Equal("узел agent-d (d) не дождался отчёта от agent-c (c)", end.Message);
        Assert.Equal([("f", "отчёт-f")], end.Results);
        Assert.Empty(InputsOf("d"));
    }

    [Fact]
    public async Task Join_ConditionalInputsInOneStep_OneRun()
    {
        var yes = new EdgeCondition(EdgeConditionKind.Contains, "отчёт");
        var (_, end) = await RunAsync(Graph("abcd", new("a", "b"), new("a", "c"), new("b", "d", yes), new("c", "d", yes)));

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        var input = Assert.Single(InputsOf("d"));
        Assert.Contains("отчёт-b", input);
        Assert.Contains("отчёт-c", input);
    }

    /// <summary>
    /// Возврат захватывает только часть входов сборщика: a больше не работает, и c обязан взять его прежний отчёт,
    /// а не остаться ждать.
    /// </summary>
    [Fact]
    public async Task Join_RepeatWithoutOneSource_UsesLastKnownReport()
    {
        var graph = Loop();
        graph = graph with { Edges = [.. graph.Edges, new("a", "c")] };
        var (_, end) = await RunAsync(graph, new() { ["b"] = Says("код-1", "код-2"), ["c"] = Says("плохо", "APPROVED") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("c", "APPROVED")], end.Results);
        Assert.Single(InputsOf("a"));
        Assert.Equal(2, InputsOf("c").Length);
        Assert.Contains("код-2", InputsOf("c")[1]);
        Assert.Contains("отчёт-a", InputsOf("c")[1]);
    }

    /// <summary>На повторе ветви разной длины снова собираются в один запуск, а не в два с устаревшим входом.</summary>
    [Fact]
    public async Task Join_RepeatWithUnevenBranches_RunsOncePerPass()
    {
        var (_, end) = await RunAsync(Graph("sabced", new("s", "a"), new("a", "b"), new("a", "c"), new("c", "e"), new("b", "d"), new("e", "d"),
            new("d", "a", new(EdgeConditionKind.NotContains, "APPROVED"), 3)),
            new() { ["e"] = Says("e-1", "e-2"), ["d"] = Says("плохо", "APPROVED") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal(2, InputsOf("d").Length);
        Assert.Contains("e-2", InputsOf("d")[1]);
    }

    [Fact]
    public async Task TwoNodesSameAgent_RunSeparately()
    {
        var graph = new WorkflowGraph("g", [new("n1", "coder", 0, 0), new("n2", "coder", 0, 0)], [new("n1", "n2")]);
        var (events, end) = await RunAsync(graph);

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([new("n1", "coder", 1), new("n2", "coder", 1)], events.OfType<NodeStarted>());
        Assert.Contains("coder (n1)\n\nотчёт-n1", Assert.Single(InputsOf("n2")));
        Assert.Equal([("n2", "отчёт-n2")], end.Results);
    }

    [Fact]
    public async Task Loop_StopsWhenConditionClears()
    {
        var (events, end) = await RunAsync(Loop(), new() { ["c"] = Says("плохо", "APPROVED") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("c", "APPROVED")], end.Results);
        Assert.Equal([1, 2], events.OfType<NodeStarted>().Where(e => e.NodeId == "b").Select(e => e.Attempt));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Loop_RepeatLimit(int limit)
    {
        var (events, end) = await RunAsync(Loop(limit), new() { ["c"] = Says("плохо") });

        Assert.Equal(GraphRunStatus.RepeatLimit, end.Status);
        Assert.Equal($"Связь agent-c (c) → agent-b (b) исчерпала предел повторов: {limit}", end.Message);
        Assert.Equal(limit, events.OfType<EdgeFired>().Count(e => e is { From: "c", To: "b" }));
        Assert.Equal(limit + 1, InputsOf("b").Length);
    }

    [Fact]
    public async Task Loop_RepeatLimit_StopsParallelBranch()
    {
        var graph = Loop(1);
        graph = graph with { Nodes = [.. graph.Nodes, new("z", "agent-z", 0, 0)], Edges = [.. graph.Edges, new("b", "z")] };
        var cancelled = false;
        var secondZ = new TaskCompletionSource();
        var (zCalls, cCalls) = (0, 0);
        var (_, end) = await RunAsync(graph, new()
        {
            // На втором проходе c исчерпывает предел, когда z уже работает.
            ["c"] = async (_, ct) =>
            {
                if (cCalls++ > 0)
                {
                    await secondZ.Task.WaitAsync(ct);
                }

                return "плохо";
            },
            ["z"] = async (_, ct) =>
            {
                if (zCalls++ > 0)
                {
                    secondZ.SetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    finally
                    {
                        cancelled = ct.IsCancellationRequested;
                    }
                }

                return "из z";
            },
        });

        Assert.Equal(GraphRunStatus.RepeatLimit, end.Status);
        Assert.True(cancelled);
    }

    [Fact]
    public async Task Loop_SecondAttemptSeesOwnPreviousReport()
    {
        await RunAsync(Loop(), new() { ["b"] = Says("код-1", "код-2"), ["c"] = Says("замечание", "APPROVED") });

        var runs = InputsOf("b");
        Assert.Equal(2, runs.Length);
        Assert.DoesNotContain("предыдущий отчёт", runs[0]);
        Assert.Contains("ЗАДАЧА", runs[1]);
        Assert.Contains("отчёт-a", runs[1]);
        Assert.Contains("замечание", runs[1]);
        Assert.Contains("## Твой предыдущий отчёт\n\nкод-1", runs[1]);
    }

    [Fact]
    public async Task EdgeFired_RepeatsLeft_CountsDown()
    {
        var (events, _) = await RunAsync(Loop(), new() { ["c"] = Says("плохо") });

        Assert.Equal([2, 1, 0], events.OfType<EdgeFired>().Where(e => e.From == "c").Select(e => e.RepeatsLeft));
    }

    /// <summary>Боковой узел отработал на каждом проходе — итог у него один, последний.</summary>
    [Fact]
    public async Task Loop_RepeatedResult_KeepsLast()
    {
        var graph = Loop();
        graph = graph with { Nodes = [.. graph.Nodes, new("z", "agent-z", 0, 0)], Edges = [.. graph.Edges, new("b", "z")] };
        var (_, end) = await RunAsync(graph, new() { ["c"] = Says("плохо", "APPROVED"), ["z"] = Says("z-1", "z-2") });

        Assert.Equal(GraphRunStatus.Completed, end.Status);
        Assert.Equal([("c", "APPROVED"), ("z", "z-2")], end.Results.Order());
    }

    [Fact]
    public async Task NodeThrows_RunFinishedNodeFailed()
    {
        var (events, end) = await RunAsync(Graph("abc", new("a", "b"), new("b", "c")),
            new() { ["b"] = (_, _) => throw new InvalidOperationException("модель недоступна") });

        Assert.Equal(GraphRunStatus.NodeFailed, end.Status);
        Assert.Equal("Узел agent-b (b) завершился ошибкой: модель недоступна", end.Message);
        Assert.DoesNotContain(events, e => e is NodeStarted { NodeId: "c" });
    }

    /// <summary>Таймаут HTTP приходит как OperationCanceledException, но запуск никто не отменял.</summary>
    [Fact]
    public async Task NodeThrowsOperationCanceled_WithoutCancel_IsNodeFailed()
    {
        var (_, end) = await RunAsync(Graph("a"), new() { ["a"] = (_, _) => throw new TaskCanceledException("таймаут модели") });

        Assert.Equal(GraphRunStatus.NodeFailed, end.Status);
        Assert.Contains("agent-a (a) завершился ошибкой: таймаут модели", end.Message);
    }

    /// <summary>Сосед, прерванный чужой ошибкой, тоже бросает; назван должен быть виновник.</summary>
    [Fact]
    public async Task NodeThrows_ParallelBranchStopped_FirstCauseWins()
    {
        var started = new TaskCompletionSource();
        var cancelled = false;
        var (_, end) = await RunAsync(Graph("abc", new("a", "b"), new("a", "c")), new()
        {
            ["b"] = async (_, ct) => { await started.Task.WaitAsync(ct); throw new InvalidOperationException("сбой b"); },
            ["c"] = async (_, ct) =>
            {
                started.SetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    cancelled = ct.IsCancellationRequested;
                }

                return "";
            },
        });

        Assert.Equal(GraphRunStatus.NodeFailed, end.Status);
        Assert.Equal("Узел agent-b (b) завершился ошибкой: сбой b", end.Message);
        Assert.True(cancelled);
    }

    [Fact]
    public async Task Cancel_MidNode_FinishesCancelled()
    {
        using var cts = new CancellationTokenSource();
        var cancelled = false;
        var (events, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b")), new()
        {
            ["a"] = async (_, ct) =>
            {
                cts.CancelAfter(50);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    cancelled = ct.IsCancellationRequested;
                }

                return "";
            },
        }, cancel: cts);

        Assert.Equal(GraphRunStatus.Cancelled, end.Status);
        Assert.Equal("Запуск графа отменён", end.Message);
        Assert.Empty(end.Results);
        Assert.True(cancelled);
        Assert.Equal([new NodeStarted("a", "agent-a", 1)], events[..^1]);
    }

    [Fact]
    public async Task Cancel_ParallelBranch()
    {
        using var cts = new CancellationTokenSource();
        var cStarted = new TaskCompletionSource();
        var (_, end) = await RunAsync(Graph("abcd", new("a", "b"), new("a", "c"), new("b", "d"), new("c", "d")), new()
        {
            // Ошибка узла из-за отмены — это отмена, а не ошибка узла.
            ["b"] = async (_, ct) =>
            {
                await cStarted.Task.WaitAsync(ct);
                await cts.CancelAsync();
                throw new IOException("соединение закрыто");
            },
            ["c"] = async (_, ct) => { cStarted.SetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; },
        }, cancel: cts);

        Assert.Equal(GraphRunStatus.Cancelled, end.Status);
        Assert.Empty(InputsOf("d"));
    }

    [Fact]
    public async Task Cancel_WhileNodeIgnoresToken_FinishesCancelledAfterNodeEnds()
    {
        using var cts = new CancellationTokenSource();
        var ended = false;
        var (events, end) = await RunAsync(Graph("ab", new GraphEdge("a", "b")), new()
        {
            ["a"] = async (_, _) =>
            {
                await cts.CancelAsync();
                await Task.Delay(500, CancellationToken.None);
                ended = true;
                return "поздний отчёт";
            },
        }, cancel: cts);

        Assert.Equal(GraphRunStatus.Cancelled, end.Status);
        Assert.True(ended);
        Assert.Contains(new NodeCompleted("a", "поздний отчёт"), events);
        Assert.Empty(events.OfType<EdgeFired>());
        Assert.Empty(InputsOf("b"));
    }

    [Fact]
    public async Task Cancel_BeforeStart_RunsNothing()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var (events, end) = await RunAsync(Graph("a"), cancel: cts);

        Assert.Single(events);
        Assert.Equal(GraphRunStatus.Cancelled, end.Status);
        Assert.Empty(this.inputs);
    }

    /// <summary>Читатель бросил перебор: узел получает отмену, и перебор не возвращает управление, пока узел жив.</summary>
    [Fact]
    public async Task ConsumerStopsReading_NodeIsStopped()
    {
        var cancelled = false;
        var runner = new GraphRunner(async (_, _, _, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                cancelled = ct.IsCancellationRequested;
            }

            return "";
        }, 1_000);
        var agent = new AgentDefinition("agent-a", "описание", "промпт", [], null, [], AgentApproval.Auto, [], []);

        async Task readFirstAsync()
        {
            await foreach (var e in runner.RunAsync(Graph("a"), [agent], "ЗАДАЧА", CancellationToken.None))
            {
                Assert.IsType<NodeStarted>(e);
                break;
            }
        }

        await readFirstAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(cancelled);
    }
}
