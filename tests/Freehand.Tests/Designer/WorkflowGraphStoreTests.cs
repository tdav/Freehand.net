using Freehand.Core.Designer;
using Xunit;

namespace Freehand.Tests.Designer;

/// <summary>Графы дизайнера: разбор и запись JSON, обнаружение, отказ ссылкам и удалению вне корней.</summary>
public sealed class WorkflowGraphStoreTests : IDisposable
{
    /// <summary>Пример из спецификации, дословно.</summary>
    internal const string SpecExample = """
        {
          "name": "dev-loop",
          "nodes": [
            { "id": "n1", "agent": "researcher", "x": 40, "y": 100 },
            { "id": "n2", "agent": "coder", "x": 370, "y": 100 },
            { "id": "n3", "agent": "reviewer", "x": 700, "y": 100 }
          ],
          "edges": [
            { "from": "n1", "to": "n2" },
            { "from": "n2", "to": "n3" },
            { "from": "n3", "to": "n2", "condition": { "kind": "notContains", "text": "APPROVED" }, "maxRepeats": 3 }
          ]
        }
        """;

    private readonly string root = Directory.CreateTempSubdirectory("freehand-graphs-").FullName;

    private string Work => Path.Combine(this.root, "work");

    private string Home => Path.Combine(this.root, "home");

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.root, recursive: true);
        }
        catch (IOException)
        {
            // Временная папка может освобождаться чуть позже на Windows.
        }
    }

    private static string WriteGraph(string graphsRoot, string name, string agent = "coder")
    {
        var file = Path.Combine(graphsRoot, name + ".json");
        Directory.CreateDirectory(graphsRoot);
        File.WriteAllText(file, $$"""{ "name": "{{name}}", "nodes": [ { "id": "n1", "agent": "{{agent}}", "x": 0, "y": 0 } ], "edges": [] }""");
        return file;
    }

    [Fact]
    public void Parse_SpecExample()
    {
        var graph = WorkflowGraphStore.Parse(SpecExample);

        Assert.Null(graph.Error);
        Assert.Equal("dev-loop", graph.Name);
        Assert.Equal(
            [new GraphNode("n1", "researcher", 40, 100), new GraphNode("n2", "coder", 370, 100), new GraphNode("n3", "reviewer", 700, 100)],
            graph.Nodes);
        Assert.Equal(3, graph.Edges.Count);
        Assert.Equal(new GraphEdge("n1", "n2"), graph.Edges[0]);
        Assert.Equal(new GraphEdge("n2", "n3"), graph.Edges[1]);
        Assert.Equal("n3", graph.Edges[2].From);
        Assert.Equal("n2", graph.Edges[2].To);
        Assert.Equal(EdgeConditionKind.NotContains, graph.Edges[2].Condition!.Kind);
        Assert.Equal("APPROVED", graph.Edges[2].Condition!.Text);
        Assert.Equal(3, graph.Edges[2].MaxRepeats);
        Assert.Null(graph.FilePath);
        Assert.False(graph.IsProject);
    }

    [Fact]
    public void Format_RoundTrips()
    {
        var graph = WorkflowGraphStore.Parse(SpecExample) with
        {
            Edges =
            [
                new GraphEdge("n1", "n2", new EdgeCondition(EdgeConditionKind.Contains, "Готово: \"да\"")),
                new GraphEdge("n3", "n2", null, 5),
                new GraphEdge("n2", "n3", new EdgeCondition(EdgeConditionKind.NotContains, "APPROVED"), 3),
            ],
            FilePath = "C:/secret/path.json",
            Error = "не должно попасть в файл",
        };

        var text = WorkflowGraphStore.Format(graph);
        var parsed = WorkflowGraphStore.Parse(text);

        Assert.Null(parsed.Error);
        Assert.Equal(graph.Name, parsed.Name);
        Assert.Equal(graph.Nodes, parsed.Nodes);
        Assert.Equal(graph.Edges, parsed.Edges);
        Assert.Equal(text, WorkflowGraphStore.Format(parsed));
        Assert.DoesNotContain("\r", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("не должно", text);
        Assert.DoesNotContain("isProject", text);
        Assert.Contains("\"kind\": \"notContains\"", text);
        Assert.Contains("\"maxRepeats\": 3", text);
        Assert.Contains("Готово", text);
        // Порядок ключей — как в примере спецификации.
        Assert.True(text.IndexOf("\"name\"", StringComparison.Ordinal) < text.IndexOf("\"nodes\"", StringComparison.Ordinal));
        Assert.True(text.IndexOf("\"nodes\"", StringComparison.Ordinal) < text.IndexOf("\"edges\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("просто текст")]
    public void Parse_BrokenJson_SetsError(string json)
    {
        var file = Path.Combine(this.Home, "workflows", "dev-loop.json");

        var graph = WorkflowGraphStore.Parse(json, file, isProject: true);

        Assert.NotNull(graph.Error);
        Assert.Equal("dev-loop", graph.Name);
        Assert.Equal(file, graph.FilePath);
        Assert.True(graph.IsProject);
        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Edges);
    }

    [Theory]
    [InlineData("{ \"kind\": \"matches\", \"text\": \"x\" }")]
    // Число вместо названия: без запрета 1 молча стало бы «не содержит».
    [InlineData("{ \"kind\": 1, \"text\": \"x\" }")]
    // Вид не указан: без запрета условие молча стало бы «содержит».
    [InlineData("{ \"text\": \"x\" }")]
    [InlineData("{ \"kind\": \"contains\" }")]
    [InlineData("{ \"kind\": \"contains\", \"text\": null }")]
    [InlineData("{ \"kind\": \"contains\", \"text\": \"x\", \"regex\": true }")]
    public void Parse_UnknownConditionKind_SetsError(string condition)
    {
        var json = $$"""
            { "name": "g", "nodes": [ { "id": "a", "agent": "x", "x": 0, "y": 0 }, { "id": "b", "agent": "x", "x": 0, "y": 0 } ],
              "edges": [ { "from": "a", "to": "b", "condition": {{condition}} } ] }
            """;

        var graph = WorkflowGraphStore.Parse(json);

        Assert.NotNull(graph.Error);
        Assert.Empty(graph.Edges);
    }

    [Theory]
    // Неизвестный ключ на каждом уровне.
    [InlineData("{ \"name\": \"g\", \"nodes\": [], \"edges\": [], \"title\": \"x\" }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \"a\", \"agent\": \"x\", \"x\": 0, \"y\": 0, \"color\": 1 } ], \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \"a\", \"agent\": \"x\", \"x\": 0, \"y\": 0 } ], \"edges\": [ { \"from\": \"a\", \"to\": \"a\", \"maxRepeat\": 3 } ] }")]
    // Пропущенное обязательное поле и null вместо списка.
    [InlineData("{ \"nodes\": [], \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": null, \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \"a\", \"x\": 0, \"y\": 0 } ], \"edges\": [] }")]
    // null вместо узла или связи.
    [InlineData("{ \"name\": \"g\", \"nodes\": [ null ], \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [], \"edges\": [ null ] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": null, \"agent\": \"x\", \"x\": 0, \"y\": 0 } ], \"edges\": [] }")]
    // Повтор id, пустой id, связь в никуда.
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \"a\", \"agent\": \"x\", \"x\": 0, \"y\": 0 }, { \"id\": \"a\", \"agent\": \"y\", \"x\": 0, \"y\": 0 } ], \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \" \", \"agent\": \"x\", \"x\": 0, \"y\": 0 } ], \"edges\": [] }")]
    [InlineData("{ \"name\": \"g\", \"nodes\": [ { \"id\": \"a\", \"agent\": \"x\", \"x\": 0, \"y\": 0 } ], \"edges\": [ { \"from\": \"a\", \"to\": \"zz\" } ] }")]
    public void Parse_BrokenStructure_SetsError(string json)
    {
        var graph = WorkflowGraphStore.Parse(json);

        Assert.NotNull(graph.Error);
        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Edges);
    }

    [Fact]
    public void Parse_ServiceKeysInJson_HaveNoEffect()
    {
        // Путь, признак проекта и ошибка задаются только вызывающим: из файла они не читаются.
        var graph = WorkflowGraphStore.Parse("{ \"name\": \"g\", \"nodes\": [], \"edges\": [], \"filePath\": \"C:/x\", \"isProject\": true, \"error\": \"e\" }");

        Assert.Null(graph.FilePath);
        Assert.False(graph.IsProject);
        Assert.Null(graph.Error);
    }

    [Fact]
    public void Parse_NameDiffersFromFileName_SetsError()
    {
        var file = Path.Combine(this.Home, "workflows", "other.json");

        var graph = WorkflowGraphStore.Parse(SpecExample, file);

        Assert.Contains("не совпадает", graph.Error);
        Assert.Equal("other", graph.Name);
    }

    [Fact]
    public void Discover_ProjectOverridesHome_BrokenFileShown_LockFilesIgnored()
    {
        WriteGraph(WorkflowGraphStore.HomeRoot(this.Home), "dev-loop", "home-agent");
        WriteGraph(WorkflowGraphStore.HomeRoot(this.Home), "research");
        var projectFile = WriteGraph(WorkflowGraphStore.ProjectRoot(this.Work), "dev-loop", "project-agent");
        File.WriteAllText(Path.Combine(WorkflowGraphStore.HomeRoot(this.Home), "broken.json"), "{ oops");
        // Девятиэтапный процесс держит в той же домашней папке свои файлы блокировок.
        File.WriteAllText(Path.Combine(WorkflowGraphStore.HomeRoot(this.Home), "bca11a6f.lock"), string.Empty);

        var graphs = WorkflowGraphStore.Discover(this.Work, this.Home);

        Assert.Equal(["broken", "dev-loop", "research"], graphs.Select(g => g.Name));
        Assert.NotNull(graphs[0].Error);
        Assert.True(graphs[1].IsProject);
        Assert.Equal(projectFile, graphs[1].FilePath);
        Assert.Equal("project-agent", graphs[1].Nodes[0].Agent);
        Assert.False(graphs[2].IsProject);
        Assert.Null(graphs[2].Error);
        Assert.Empty(WorkflowGraphStore.Discover(Path.Combine(this.root, "нет-такой"), Path.Combine(this.root, "и-такой")));
    }

    [Theory]
    [InlineData(".freehand")]
    [InlineData(".freehand/workflows")]
    public async Task Discover_SkipsLinkedProjectFolder(string linked)
    {
        var target = Path.Combine(this.root, "elsewhere");
        var victim = WriteGraph(linked == ".freehand" ? Path.Combine(target, "workflows") : target, "victim");
        var before = File.ReadAllText(victim);
        var link = Path.Combine([this.Work, .. linked.Split('/')]);
        await AgentStoreTests.LinkAsync(link, target);

        try
        {
            var throughLink = Path.Combine(WorkflowGraphStore.ProjectRoot(this.Work), "victim.json");
            Assert.True(File.Exists(throughLink));
            Assert.Empty(WorkflowGraphStore.Discover(this.Work, this.Home));

            var graph = WorkflowGraphStore.Parse(before) with { IsProject = true, Nodes = [] };
            Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Save(graph, this.Work, this.Home));
            Assert.Throws<InvalidOperationException>(() =>
                WorkflowGraphStore.Delete(graph with { FilePath = throughLink }, this.Work, this.Home));
            Assert.Equal(before, File.ReadAllText(victim));
        }
        finally
        {
            // Убирается только ссылка, чтобы очистка временной папки не шла по ней.
            Directory.Delete(link);
        }
    }

    [Fact]
    public void Save_NormalizesName_RefusesBrokenGraph()
    {
        var graph = WorkflowGraphStore.Parse(SpecExample) with { Name = "Dev Loop" };

        var saved = WorkflowGraphStore.Save(graph, this.Work, this.Home);

        Assert.Null(saved.Error);
        Assert.Equal("dev-loop", saved.Name);
        Assert.Equal(Path.Combine(WorkflowGraphStore.HomeRoot(this.Home), "dev-loop.json"), saved.FilePath);
        Assert.Equal(graph.Edges, Assert.Single(WorkflowGraphStore.Discover(this.Work, this.Home)).Edges);
        var project = WorkflowGraphStore.Save(graph with { IsProject = true }, this.Work, this.Home);
        Assert.True(project.IsProject);
        Assert.Equal(Path.Combine(WorkflowGraphStore.ProjectRoot(this.Work), "dev-loop.json"), project.FilePath);
        WorkflowGraphStore.Delete(project, this.Work, this.Home);
        Assert.Throws<ArgumentException>(() => WorkflowGraphStore.Save(graph with { Name = "../Граф" }, this.Work, this.Home));

        // Граф, прочитанный с ошибкой, пуст: его запись стёрла бы файл, который ещё можно исправить.
        var broken = WorkflowGraphStore.Parse("{ oops", saved.FilePath);
        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Save(broken, this.Work, this.Home));
        Assert.Equal(3, WorkflowGraphStore.Parse(File.ReadAllText(saved.FilePath!), saved.FilePath).Nodes.Count);
    }

    [Fact]
    public void Delete_RefusesOutsideRoots()
    {
        var outside = WriteGraph(Path.Combine(this.root, "elsewhere"), "victim");
        var nested = WriteGraph(Path.Combine(WorkflowGraphStore.HomeRoot(this.Home), "sub"), "deep");
        var notJson = Path.Combine(WorkflowGraphStore.HomeRoot(this.Home), "bca11a6f.lock");
        File.WriteAllText(notJson, string.Empty);
        var project = WriteGraph(WorkflowGraphStore.ProjectRoot(this.Work), "mine");
        var home = WriteGraph(WorkflowGraphStore.HomeRoot(this.Home), "shared");
        var graph = WorkflowGraphStore.Parse(File.ReadAllText(outside), outside);
        var sneaky = Path.Combine(WorkflowGraphStore.ProjectRoot(this.Work), "..", "..", "..", "elsewhere", "victim.json");

        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Delete(graph, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Delete(graph with { FilePath = sneaky }, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Delete(graph with { FilePath = nested }, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Delete(graph with { FilePath = notJson }, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => WorkflowGraphStore.Delete(graph with { FilePath = null }, this.Work, this.Home));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(nested));
        Assert.True(File.Exists(notJson));

        WorkflowGraphStore.Delete(graph with { FilePath = project }, this.Work, this.Home);
        WorkflowGraphStore.Delete(graph with { FilePath = home }, this.Work, this.Home);

        Assert.False(File.Exists(project));
        Assert.False(File.Exists(home));
    }
}
