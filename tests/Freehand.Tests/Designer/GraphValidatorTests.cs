using Freehand.Core.Designer;
using Xunit;

namespace Freehand.Tests.Designer;

/// <summary>Проверка схемы: по тесту на каждый код ошибки, допустимые схемы, начальный узел и строка разрешений.</summary>
public sealed class GraphValidatorTests
{
    private static readonly GraphValidationContext Context = new(HyperlightEnabled: true, new HashSet<string>());

    private static AgentDefinition Agent(string name, string[] tools, string[]? folders = null, string[]? sites = null) =>
        new(name, "описание", "промпт", [], null, tools, AgentApproval.Ask, folders ?? [], sites ?? []);

    private static readonly AgentDefinition[] Agents =
    [
        Agent("a", [AgentTools.FileRead]),
        Agent("b", [AgentTools.FileRead, AgentTools.FileWrite]),
        Agent("c", [AgentTools.FileRead]),
        Agent("d", [AgentTools.FileRead]),
    ];

    /// <summary>Граф, где id узла совпадает с именем агента.</summary>
    private static WorkflowGraph Graph(string[] nodes, params GraphEdge[] edges) =>
        new("g", [.. nodes.Select(n => new GraphNode(n, n, 0, 0))], edges);

    private static IReadOnlyList<GraphIssue> Validate(WorkflowGraph graph) => GraphValidator.Validate(graph, Agents, Context);

    /// <summary>Граф из одного узла с данным агентом — для правил разрешений.</summary>
    private static IReadOnlyList<GraphIssue> ValidateAgent(AgentDefinition agent, GraphValidationContext? context = null) =>
        GraphValidator.Validate(new WorkflowGraph("g", [new GraphNode("n1", agent.Name, 0, 0)], []), [agent], context ?? Context);

    [Fact]
    public void Validate_NoNodes()
    {
        var issue = Assert.Single(Validate(Graph([])));

        Assert.Equal("no-nodes", issue.Code);
        Assert.Null(issue.NodeId);
        Assert.Null(issue.EdgeIndex);
    }

    [Fact]
    public void Validate_StartCount()
    {
        var two = Assert.Single(Validate(Graph(["a", "b"])));
        Assert.Equal("start-count", two.Code);
        Assert.Contains("a, b", two.Message);

        // Ни одного начального: кольцо. Вместе с ним приходит и цикл без предела — это одна и та же беда.
        var none = Validate(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "a")));
        Assert.Equal(["cycle-without-limit", "start-count"], none.Select(i => i.Code).Order());
    }

    [Fact]
    public void Validate_Unreachable()
    {
        // Недостижимый узел в одиночку не встречается: при единственном начальном узле в него обязана входить
        // связь без предела из такого же недостижимого узла, а это цикл без предела.
        var issues = Validate(Graph(["a", "c", "d"], new GraphEdge("c", "d"), new GraphEdge("d", "c")));

        Assert.Equal(["cycle-without-limit", "unreachable", "unreachable"], issues.Select(i => i.Code).Order());
        Assert.Equal(["c", "d"], issues.Where(i => i.Code == "unreachable").Select(i => i.NodeId));
    }

    [Fact]
    public void Validate_CycleWithoutLimit()
    {
        var issue = Assert.Single(Validate(Graph(["a", "b", "c"], new GraphEdge("a", "b"), new GraphEdge("b", "c"), new GraphEdge("c", "b"))));

        Assert.Equal("cycle-without-limit", issue.Code);
        Assert.Equal(2, issue.EdgeIndex);
        Assert.Contains("b → c → b", issue.Message);

        // Условие на связи цикл не ограничивает: нужен именно предел.
        var conditional = new GraphEdge("c", "b", new EdgeCondition(EdgeConditionKind.NotContains, "APPROVED"));
        Assert.Equal("cycle-without-limit", Assert.Single(Validate(Graph(["a", "b", "c"], new GraphEdge("a", "b"), new GraphEdge("b", "c"), conditional))).Code);
    }

    [Fact]
    public void Validate_MissingAgent()
    {
        var issue = Assert.Single(Validate(Graph(["a", "ghost"], new GraphEdge("a", "ghost"))));

        Assert.Equal("missing-agent", issue.Code);
        Assert.Equal("ghost", issue.NodeId);
    }

    [Fact]
    public void Validate_SelfEdge()
    {
        var issue = Assert.Single(Validate(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "b"))));

        Assert.Equal("self-edge", issue.Code);
        Assert.Equal(1, issue.EdgeIndex);
        Assert.Equal("b", issue.NodeId);
    }

    [Fact]
    public void Validate_DuplicateEdge()
    {
        var conditional = new GraphEdge("a", "b", new EdgeCondition(EdgeConditionKind.Contains, "x"));

        var issue = Assert.Single(Validate(Graph(["a", "b"], new GraphEdge("a", "b"), conditional)));

        Assert.Equal("duplicate-edge", issue.Code);
        Assert.Equal(1, issue.EdgeIndex);
    }

    [Theory]
    [InlineData("model", "/model")]
    [InlineData("help", "help")]
    [InlineData("code-audit", "Code-Audit")]
    public void Validate_ReservedName(string name, string reserved)
    {
        var context = Context with { ReservedNames = new HashSet<string> { reserved, "/stop" } };

        var issue = Assert.Single(GraphValidator.Validate(Graph(["a"]) with { Name = name }, Agents, context));

        Assert.Equal("reserved-name", issue.Code);
    }

    [Theory]
    [InlineData("Dev Loop")]
    [InlineData("граф")]
    [InlineData("")]
    [InlineData("../x")]
    public void Validate_BadName(string name)
    {
        var issue = Assert.Single(Validate(Graph(["a"]) with { Name = name }));

        Assert.Equal("bad-name", issue.Code);
    }

    [Theory]
    [InlineData(EdgeConditionKind.Contains, "")]
    [InlineData(EdgeConditionKind.NotContains, "")]
    [InlineData(EdgeConditionKind.Contains, "  ")]
    public void Validate_EmptyConditionText(EdgeConditionKind kind, string text)
    {
        // Пустой текст содержится в любом отчёте: «содержит» стало бы «всегда», «не содержит» — «никогда».
        var issue = Assert.Single(Validate(Graph(["a", "b"], new GraphEdge("a", "b", new EdgeCondition(kind, text)))));

        Assert.Equal("empty-condition", issue.Code);
        Assert.Equal(0, issue.EdgeIndex);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_BadMaxRepeats(int maxRepeats)
    {
        var issue = Assert.Single(Validate(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "a", null, maxRepeats))));

        Assert.Equal("bad-max-repeats", issue.Code);
        Assert.Equal(1, issue.EdgeIndex);
    }

    [Fact]
    public void Validate_ShellWithFolders()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.FileRead, AgentTools.Shell], folders: ["src"])));

        Assert.Equal("shell-with-folders", issue.Code);
        Assert.Equal("n1", issue.NodeId);
    }

    [Fact]
    public void Validate_ShellWithSites()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.Shell], sites: ["learn.microsoft.com"])));

        Assert.Equal("shell-with-sites", issue.Code);
        Assert.Equal("n1", issue.NodeId);
    }

    [Fact]
    public void Validate_SitesWithWebSearch()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.Sandbox, AgentTools.WebSearch], sites: ["learn.microsoft.com"])));

        Assert.Equal("sites-with-web-search", issue.Code);
        Assert.Equal("n1", issue.NodeId);
    }

    [Fact]
    public void Validate_SitesWithMcp()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.Sandbox, AgentTools.McpPrefix + "github"], sites: ["learn.microsoft.com"])));

        Assert.Equal("sites-with-mcp", issue.Code);
        Assert.Equal("n1", issue.NodeId);
    }

    [Fact]
    public void Validate_FoldersWithMcp()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.FileRead, AgentTools.McpPrefix + "github"], folders: ["src"])));

        Assert.Equal("folders-with-mcp", issue.Code);
        Assert.Equal("n1", issue.NodeId);
    }

    [Fact]
    public void Validate_SandboxDisabled()
    {
        var agent = Agent("x", [AgentTools.FileRead, AgentTools.Sandbox]);

        var issue = Assert.Single(ValidateAgent(agent, Context with { HyperlightEnabled = false }));

        Assert.Equal("sandbox-disabled", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        Assert.Empty(ValidateAgent(agent));
    }

    [Fact]
    public void Validate_SandboxOneFolder()
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.Sandbox], folders: ["src", "docs"])));

        Assert.Equal("sandbox-one-folder", issue.Code);
        Assert.Equal("n1", issue.NodeId);

        // Одна папка и несколько папок без песочницы допустимы.
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.Sandbox], folders: ["src"])));
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.FileRead], folders: ["src", "docs"])));
    }

    [Fact]
    public void Validate_SandboxNeedsWrite()
    {
        var agent = Agent("x", [AgentTools.FileRead, AgentTools.Sandbox]);
        var strict = Context with { SandboxNeedsFileWrite = true };

        var issue = Assert.Single(ValidateAgent(agent, strict));

        Assert.Equal("sandbox-needs-write", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        // Правило включается только признаком из пробы Hyperlight.
        Assert.Empty(ValidateAgent(agent));
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.FileRead, AgentTools.FileWrite, AgentTools.Sandbox]), strict));
    }

    [Theory]
    [InlineData("file-reed")]
    [InlineData("mcp:")]
    public void Validate_UnknownTool(string tool)
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.FileRead, tool])));

        Assert.Equal("unknown-tool", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        Assert.Contains(tool, issue.Message);
    }

    [Fact]
    public void Validate_AgentFileError()
    {
        // Агент прочитан с ошибкой: его разрешения неизвестны, поэтому дальше они не проверяются.
        var broken = AgentStore.Parse("---\nname: x\ntool: [shell]\nfolders: [src]\n---\nПромпт\n");

        var issue = Assert.Single(ValidateAgent(broken));

        Assert.Equal("agent-file-error", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        Assert.Contains("«tool»", issue.Message);
    }

    [Fact]
    public void Validate_GraphFileError()
    {
        // Код сверх списка плана: граф, прочитанный с ошибкой, иначе выглядел бы как «нет узлов».
        var broken = Assert.Single(Validate(WorkflowGraphStore.Parse("{ oops")));
        Assert.Equal("graph-file-error", broken.Code);

        // Собранный в памяти граф с тем, что разбор файла отклонил бы: связь в никуда, повтор id.
        var dangling = Assert.Single(Validate(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "zz"))));
        Assert.Equal("graph-file-error", dangling.Code);
        Assert.Equal(1, dangling.EdgeIndex);
        var duplicateId = Assert.Single(Validate(Graph(["a", "b", "b"], new GraphEdge("a", "b"))));
        Assert.Equal("graph-file-error", duplicateId.Code);
        Assert.Equal("b", duplicateId.NodeId);
    }

    [Fact]
    public void Validate_SpecExample_NoIssues()
    {
        var graph = WorkflowGraphStore.Parse(WorkflowGraphStoreTests.SpecExample);
        // Строгое окружение: шаблоны обязаны проходить и без Hyperlight, и с запретом песочницы без записи.
        var strict = new GraphValidationContext(HyperlightEnabled: false, new HashSet<string> { "/model", "/help", "code-audit" }, SandboxNeedsFileWrite: true);

        Assert.Empty(GraphValidator.Validate(graph, AgentStore.Templates, strict));
        Assert.All(AgentStore.Templates, template => Assert.Empty(ValidateAgent(template, strict)));
    }

    [Fact]
    public void Validate_UnconditionalReturnWithLimit_Ok() =>
        Assert.Empty(Validate(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "a", null, GraphValidator.DefaultMaxRepeats))));

    [Fact]
    public void Validate_TwoNodesSameAgent_Ok()
    {
        var graph = new WorkflowGraph("g", [new GraphNode("n1", "b", 0, 0), new GraphNode("n2", "b", 300, 0)], [new GraphEdge("n1", "n2")]);

        Assert.Empty(Validate(graph));

        // Неисполнимые разрешения общего агента показываются на каждом его узле.
        var bad = Agent("b", [AgentTools.Shell], folders: ["src"]);
        Assert.Equal(["n1", "n2"], GraphValidator.Validate(graph, [bad], Context).Select(i => i.NodeId));
    }

    [Fact]
    public void Validate_ShellWithoutFileWrite_Ok() =>
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.FileRead, AgentTools.Shell])));

    [Fact]
    public void StartNodeId_IgnoresReturnEdges()
    {
        Assert.Equal("n1", GraphValidator.StartNodeId(WorkflowGraphStore.Parse(WorkflowGraphStoreTests.SpecExample)));
        // Возврат в начальный узел не лишает его звания начального.
        Assert.Equal("a", GraphValidator.StartNodeId(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "a", null, 3))));
        // Та же связь без предела — обычная входящая: начального узла нет.
        Assert.Null(GraphValidator.StartNodeId(Graph(["a", "b"], new GraphEdge("a", "b"), new GraphEdge("b", "a"))));
        Assert.Null(GraphValidator.StartNodeId(Graph(["a", "b"])));
        Assert.Null(GraphValidator.StartNodeId(Graph([])));
        Assert.Equal("a", GraphValidator.StartNodeId(Graph(["a"], new GraphEdge("a", "a"))));
    }

    [Fact]
    public void PermissionSummary_ReadOnlyWithFolders() =>
        Assert.Equal("только чтение · src, docs", GraphValidator.PermissionSummary(Agent("x", [AgentTools.FileRead], folders: ["src", "docs"])));

    [Fact]
    public void PermissionSummary_Shell()
    {
        Assert.Equal("полный доступ (оболочка)", GraphValidator.PermissionSummary(Agent("x", [AgentTools.Shell])));
        // Оболочка без «Запись файлов» — всё равно не «только чтение».
        Assert.Equal("полный доступ (оболочка)", GraphValidator.PermissionSummary(Agent("x", [AgentTools.FileRead, AgentTools.Shell])));
    }

    [Fact]
    public void PermissionSummary_SandboxWithSites() =>
        Assert.Equal("песочница · learn.microsoft.com", GraphValidator.PermissionSummary(Agent("x", [AgentTools.Sandbox], sites: ["learn.microsoft.com"])));

    [Fact]
    public void PermissionSummary_Other()
    {
        Assert.Equal("без инструментов", GraphValidator.PermissionSummary(Agent("x", [])));
        Assert.Equal("чтение, запись, MCP github", GraphValidator.PermissionSummary(Agent("x", [AgentTools.FileRead, AgentTools.FileWrite, "mcp:github"])));
        Assert.Equal("чтение, песочница · src · learn.microsoft.com",
            GraphValidator.PermissionSummary(Agent("x", [AgentTools.FileRead, AgentTools.Sandbox], folders: ["src"], sites: ["learn.microsoft.com"])));
    }

    [Theory]
    [InlineData("../elsewhere")]
    [InlineData("src/../../elsewhere")]
    [InlineData("src\\..\\..\\elsewhere")]
    [InlineData("/etc")]
    [InlineData("..")]
    [InlineData(" ")]
    public void Validate_FolderOutside(string folder)
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.FileRead], folders: ["src", folder])));

        Assert.Equal("folder-outside", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        Assert.Contains($"«{folder}»", issue.Message);
    }

    [Fact]
    public void Validate_FolderInside_Ok() =>
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.FileRead], folders: ["src", "./docs/", "src/../docs", ".freehand/agents", "..notes"])));

    [Theory]
    [InlineData("*.microsoft.com")]
    [InlineData("два слова")]
    [InlineData("file:///c:/")]
    [InlineData("")]
    public void Validate_BadSite(string site)
    {
        var issue = Assert.Single(ValidateAgent(Agent("x", [AgentTools.Sandbox], sites: ["learn.microsoft.com", site])));

        Assert.Equal("bad-site", issue.Code);
        Assert.Equal("n1", issue.NodeId);
        Assert.Contains($"«{site}»", issue.Message);
    }

    [Fact]
    public void Validate_GoodSites_Ok() =>
        Assert.Empty(ValidateAgent(Agent("x", [AgentTools.Sandbox], sites: ["learn.microsoft.com", "http://127.0.0.1:8080", "https://example.org/docs"])));
}
