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
}
