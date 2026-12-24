using System.Diagnostics;
using System.Text.RegularExpressions;
using Freehand.Core.Designer;
using Xunit;

namespace Freehand.Tests.Designer;

/// <summary>Агенты дизайнера: разбор и запись <c>AGENT.md</c>, обнаружение, отказ ссылкам и удалению вне корней.</summary>
public sealed class AgentStoreTests : IDisposable
{
    /// <summary>Пример из спецификации, дословно.</summary>
    internal const string SpecExample = """
        ---
        name: reviewer
        description: Проверяет дифф и отвечает APPROVED или списком замечаний
        skills: [code-audit]
        model:            # пусто — модель чата
        tools: [file-read, sandbox]   # file-read | file-write | shell | sandbox | web-search | mcp:<сервер>
        approval: ask     # ask | auto
        folders: [src, docs]
        sites: [learn.microsoft.com]
        ---
        Ты — ревьюер кода. ...
        """;

    private readonly string root = Directory.CreateTempSubdirectory("freehand-agents-").FullName;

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

    /// <summary>Ставит ссылку на папку: junction на Windows (не требует прав), символическую — иначе.</summary>
    internal static async Task LinkAsync(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, mklink.ExitCode);
    }

    private static string WriteAgent(string agentsRoot, string name, string description)
    {
        var file = Path.Combine(agentsRoot, name, "AGENT.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"---\nname: {name}\ndescription: {description}\ntools: [file-read]\n---\nПромпт {name}\n");
        return file;
    }

    [Fact]
    public void Parse_ReadsAllFields()
    {
        var agent = AgentStore.Parse(SpecExample);

        Assert.Null(agent.Error);
        Assert.Equal("reviewer", agent.Name);
        Assert.Equal("Проверяет дифф и отвечает APPROVED или списком замечаний", agent.Description);
        Assert.Equal(["code-audit"], agent.Skills);
        Assert.Null(agent.Model);
        Assert.Equal([AgentTools.FileRead, AgentTools.Sandbox], agent.Tools);
        Assert.Equal(AgentApproval.Ask, agent.Approval);
        Assert.Equal(["src", "docs"], agent.Folders);
        Assert.Equal(["learn.microsoft.com"], agent.Sites);
        Assert.Equal("Ты — ревьюер кода. ...", agent.Prompt);
        Assert.Null(agent.FilePath);
        Assert.False(agent.IsProject);
    }

    [Fact]
    public void Parse_BlockLists_Quotes_AndComments()
    {
        var agent = AgentStore.Parse("""
            ---
            # комментарий целой строкой
            name: "Helper"
            description: 'Текст с # решёткой и: двоеточием'
            tools:
              - file-read
              - "mcp:github"
            approval: auto
            folders: ["мои документы", 'a,b']
            ---
            Тело
            ---
            и ещё строка после черты
            """);

        Assert.Null(agent.Error);
        Assert.Equal("helper", agent.Name);
        Assert.Equal("Текст с # решёткой и: двоеточием", agent.Description);
        Assert.Equal(["file-read", "mcp:github"], agent.Tools);
        Assert.Equal(AgentApproval.Auto, agent.Approval);
        Assert.Equal(["мои документы", "a,b"], agent.Folders);
        Assert.Equal("Тело\n---\nи ещё строка после черты", agent.Prompt);
    }

    [Fact]
    public void Format_RoundTrips()
    {
        var agent = new AgentDefinition(
            "my-agent",
            "Описание: с \"кавычками\", # решёткой и \\ чертой",
            "Первая строка\n\n---\nВторая строка",
            ["code-audit", "с пробелом"],
            "qwen2.5:7b",
            [AgentTools.FileRead, AgentTools.FileWrite, AgentTools.McpPrefix + "github"],
            AgentApproval.Auto,
            ["src", "мои документы", "a,b", "C:\\work\\docs"],
            ["learn.microsoft.com"]);

        var text = AgentStore.Format(agent);
        var parsed = AgentStore.Parse(text);

        Assert.Null(parsed.Error);
        Assert.Equal(agent.Name, parsed.Name);
        Assert.Equal(agent.Description, parsed.Description);
        Assert.Equal(agent.Prompt, parsed.Prompt);
        Assert.Equal(agent.Skills, parsed.Skills);
        Assert.Equal(agent.Model, parsed.Model);
        Assert.Equal(agent.Tools, parsed.Tools);
        Assert.Equal(agent.Approval, parsed.Approval);
        Assert.Equal(agent.Folders, parsed.Folders);
        Assert.Equal(agent.Sites, parsed.Sites);
        Assert.Equal(text, AgentStore.Format(parsed));

        // Порядок ключей — как в примере спецификации.
        var keys = text.Split('\n').Skip(1).TakeWhile(l => l != "---").Select(l => l[..l.IndexOf(':')]);
        Assert.Equal(["name", "description", "skills", "model", "tools", "approval", "folders", "sites"], keys);

        // Пустые значения тоже переживают круг.
        var empty = AgentStore.Parse(AgentStore.Format(new AgentDefinition("e", string.Empty, string.Empty, [], null, [], AgentApproval.Ask, [], [])));
        Assert.Null(empty.Error);
        Assert.Null(empty.Model);
        Assert.Empty(empty.Tools);
        Assert.Equal(AgentApproval.Ask, empty.Approval);

        // Пример спецификации после разбора и записи читается так же.
        var spec = AgentStore.Parse(SpecExample);
        var again = AgentStore.Parse(AgentStore.Format(spec));
        Assert.Equal(spec.Tools, again.Tools);
        Assert.Equal(spec.Folders, again.Folders);
        Assert.Equal(spec.Description, again.Description);
    }

    [Fact]
    public void Parse_UnknownKey_SetsError()
    {
        // Опечатка в ключе: без ошибки агент молча остался бы без инструментов.
        var agent = AgentStore.Parse("---\nname: a\ntool: [shell]\n---\nПромпт\n");

        Assert.NotNull(agent.Error);
        Assert.Contains("«tool»", agent.Error);
        Assert.Empty(agent.Tools);
    }

    [Theory]
    [InlineData("file-reed")]
    [InlineData("mcp:")]
    [InlineData("Shell")]
    public void Parse_UnknownTool_SetsError(string tool)
    {
        var agent = AgentStore.Parse($"---\nname: a\napproval: auto\nfolders: [src]\ntools: [file-read, {tool}]\n---\nПромпт\n");

        Assert.NotNull(agent.Error);
        Assert.Contains($"«{tool}»", agent.Error);
        // Файл с ошибкой прав не даёт: ни инструментов, ни автоодобрения из разобранной части.
        Assert.Empty(agent.Tools);
        Assert.Empty(agent.Folders);
        Assert.Equal(AgentApproval.Ask, agent.Approval);
    }

    [Fact]
    public void Parse_NameDiffersFromFolder_SetsError()
    {
        // Иначе два файла с одним именем: второй молча пропал бы из списка.
        var file = Path.Combine(this.Home, "agents", "coder", "AGENT.md");

        var agent = AgentStore.Parse(SpecExample, file);

        Assert.Contains("не совпадает", agent.Error);
        Assert.Equal("coder", agent.Name);
        Assert.Null(AgentStore.Parse(SpecExample, Path.Combine(this.Home, "agents", "Reviewer", "AGENT.md")).Error);
    }

    [Fact]
    public void Save_RefusesAgentReadWithError()
    {
        var file = WriteAgent(AgentStore.HomeRoot(this.Home), "broken", "исправимый");
        File.WriteAllText(file, "---\nname: broken\ntool: [shell]\n---\nЦенный промпт\n");
        var broken = Assert.Single(AgentStore.Discover(this.Work, this.Home));

        Assert.NotNull(broken.Error);
        Assert.Throws<InvalidOperationException>(() => AgentStore.Save(broken, this.Work, this.Home));
        Assert.Contains("tool: [shell]", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("approval: yes", "approval")]
    [InlineData("sites: [a]", "дважды")]
    [InlineData("  indented: 1", "не разобрана")]
    [InlineData("skills: [a, b", "не закрыто")]
    [InlineData("description: \"a\" b", "Лишний текст")]
    [InlineData("name: Ревьюер", "латинские")]
    public void Parse_BrokenHeader_SetsError(string line, string expected)
    {
        var agent = AgentStore.Parse($"---\nsites: []\n{line}\n---\nПромпт\n");

        Assert.Contains(expected, agent.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("Просто текст без заголовка")]
    [InlineData("---\nname: a\nзаголовок не закрыт")]
    public void Parse_EmptyFile_SetsError(string text)
    {
        var file = Path.Combine(this.Home, "agents", "my-agent", "AGENT.md");

        var agent = AgentStore.Parse(text, file, isProject: true);

        Assert.NotNull(agent.Error);
        Assert.Equal("my-agent", agent.Name);
        Assert.Equal(file, agent.FilePath);
        Assert.True(agent.IsProject);
    }

    [Fact]
    public void Discover_ProjectOverridesHome()
    {
        WriteAgent(AgentStore.HomeRoot(this.Home), "reviewer", "общий");
        WriteAgent(AgentStore.HomeRoot(this.Home), "coder", "общий");
        var projectFile = WriteAgent(AgentStore.ProjectRoot(this.Work), "reviewer", "проектный");

        var agents = AgentStore.Discover(this.Work, this.Home);

        Assert.Equal(["coder", "reviewer"], agents.Select(a => a.Name));
        Assert.False(agents[0].IsProject);
        Assert.True(agents[1].IsProject);
        Assert.Equal("проектный", agents[1].Description);
        Assert.Equal(projectFile, agents[1].FilePath);
        Assert.All(agents, a => Assert.Null(a.Error));
    }

    [Fact]
    public void Discover_BrokenFile_ReturnedWithError_OthersWork()
    {
        WriteAgent(AgentStore.HomeRoot(this.Home), "good", "рабочий");
        var broken = Path.Combine(AgentStore.HomeRoot(this.Home), "broken", "AGENT.md");
        Directory.CreateDirectory(Path.GetDirectoryName(broken)!);
        File.WriteAllText(broken, string.Empty);

        var agents = AgentStore.Discover(this.Work, this.Home);

        Assert.Equal(["broken", "good"], agents.Select(a => a.Name));
        Assert.NotNull(agents[0].Error);
        Assert.Null(agents[1].Error);
        Assert.Empty(AgentStore.Discover(Path.Combine(this.root, "нет-такой"), Path.Combine(this.root, "и-такой")));
    }

    [Theory]
    [InlineData(".freehand")]
    [InlineData(".freehand/agents")]
    public async Task Discover_SkipsLinkedProjectFolder(string linked)
    {
        // Чужой репозиторий подсовывает ссылку: агент за ней не должен ни читаться, ни перезаписываться.
        var target = Path.Combine(this.root, "elsewhere");
        var agentsBehindLink = linked == ".freehand" ? Path.Combine(target, "agents") : target;
        var victim = WriteAgent(agentsBehindLink, "victim", "за ссылкой");
        var before = File.ReadAllText(victim);
        var link = Path.Combine([this.Work, .. linked.Split('/')]);
        await LinkAsync(link, target);

        try
        {
            Assert.True(File.Exists(Path.Combine(AgentStore.ProjectRoot(this.Work), "victim", "AGENT.md")));
            Assert.Empty(AgentStore.Discover(this.Work, this.Home));

            var agent = AgentStore.Parse(before) with { IsProject = true, Description = "перезаписан" };
            Assert.Throws<InvalidOperationException>(() => AgentStore.Save(agent, this.Work, this.Home));
            Assert.Equal(before, File.ReadAllText(victim));
        }
        finally
        {
            // Убирается только ссылка, чтобы очистка временной папки не шла по ней.
            Directory.Delete(link);
        }
    }

    [Fact]
    public void NormalizeName_Cyrillic_Spaces_Upper()
    {
        Assert.Equal("2", AgentStore.NormalizeName("Мой Ревьюер 2"));
        Assert.Equal("my-reviewer-2", AgentStore.NormalizeName("  My Reviewer_2 "));
        Assert.Equal("a-b", AgentStore.NormalizeName("../A//b.."));
        Assert.Equal(string.Empty, AgentStore.NormalizeName("Ревьюер"));
        Assert.Equal(string.Empty, AgentStore.NormalizeName("  "));
        Assert.Matches(new Regex("^[a-z0-9-]*$"), AgentStore.NormalizeName("Мой Ревьюер 2"));
    }

    [Fact]
    public void Save_WritesIntoRootAndReturnsWhatDiskHolds()
    {
        var agent = AgentStore.Parse(SpecExample) with { Name = "My Reviewer" };

        var saved = AgentStore.Save(agent, this.Work, this.Home);

        Assert.Equal("my-reviewer", saved.Name);
        Assert.Equal(Path.Combine(AgentStore.HomeRoot(this.Home), "my-reviewer", "AGENT.md"), saved.FilePath);
        Assert.Null(saved.Error);
        var found = Assert.Single(AgentStore.Discover(this.Work, this.Home));
        Assert.Equal(saved.Name, found.Name);
        Assert.Equal(saved.Tools, found.Tools);
        Assert.Equal(saved.Prompt, found.Prompt);
        // Место записи выбирает IsProject: проектный агент ложится в рабочую папку и перекрывает общего.
        var project = AgentStore.Save(agent with { IsProject = true, Description = "проектный" }, this.Work, this.Home);
        Assert.True(project.IsProject);
        Assert.Equal(Path.Combine(AgentStore.ProjectRoot(this.Work), "my-reviewer", "AGENT.md"), project.FilePath);
        Assert.Equal("проектный", Assert.Single(AgentStore.Discover(this.Work, this.Home)).Description);
        Assert.Empty(Directory.GetFiles(AgentStore.ProjectRoot(this.Work), "*.tmp", SearchOption.AllDirectories));
        Assert.Throws<ArgumentException>(() => AgentStore.Save(agent with { Name = "Ревьюер" }, this.Work, this.Home));
    }

    [Fact]
    public void Delete_RefusesOutsideRoots()
    {
        var outside = WriteAgent(Path.Combine(this.root, "elsewhere"), "victim", "чужой");
        var nested = WriteAgent(Path.Combine(AgentStore.HomeRoot(this.Home), "a"), "deep", "глубже корня");
        var project = WriteAgent(AgentStore.ProjectRoot(this.Work), "mine", "свой");
        var home = WriteAgent(AgentStore.HomeRoot(this.Home), "shared", "общий");
        var agent = AgentStore.Parse(File.ReadAllText(outside), outside);

        Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent, this.Work, this.Home));
        // Путь, который начинается в корне, но выходит из него через «..».
        var sneaky = Path.Combine(AgentStore.ProjectRoot(this.Work), "mine", "..", "..", "..", "..", "elsewhere", "victim", "AGENT.md");
        Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent with { FilePath = sneaky }, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent with { FilePath = nested }, this.Work, this.Home));
        Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent with { FilePath = null }, this.Work, this.Home));
        // Сам корень удалить нельзя: файл прямо в нём — не агент.
        var inRoot = Path.Combine(AgentStore.HomeRoot(this.Home), "AGENT.md");
        File.WriteAllText(inRoot, "x");
        Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent with { FilePath = inRoot }, this.Work, this.Home));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(nested));

        AgentStore.Delete(agent with { FilePath = project }, this.Work, this.Home);
        AgentStore.Delete(agent with { FilePath = home }, this.Work, this.Home);

        Assert.False(Directory.Exists(Path.GetDirectoryName(project)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(home)));
        Assert.True(Directory.Exists(AgentStore.ProjectRoot(this.Work)));
    }

    [Fact]
    public async Task Delete_RefusesThroughLinkedProjectFolder()
    {
        var target = Path.Combine(this.root, "elsewhere");
        var victim = WriteAgent(target, "victim", "за ссылкой");
        var link = AgentStore.ProjectRoot(this.Work);
        await LinkAsync(link, target);

        try
        {
            var agent = AgentStore.Parse(File.ReadAllText(victim), Path.Combine(link, "victim", "AGENT.md"), isProject: true);

            Assert.Throws<InvalidOperationException>(() => AgentStore.Delete(agent, this.Work, this.Home));
            Assert.True(File.Exists(victim));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void Templates_HasFourValidAgents()
    {
        var templates = AgentStore.Templates;

        Assert.Equal(["researcher", "coder", "tester", "reviewer"], templates.Select(t => t.Name));
        Assert.All(templates, t =>
        {
            Assert.Null(t.Error);
            Assert.False(string.IsNullOrWhiteSpace(t.Prompt));
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.NotEmpty(t.Tools);
            Assert.Empty(t.Folders);
            Assert.Empty(t.Sites);
        });

        var reviewer = templates[3];
        Assert.Equal([AgentTools.FileRead], reviewer.Tools);
        Assert.Contains("APPROVED", reviewer.Prompt);
        Assert.Equal([AgentTools.FileRead, AgentTools.FileWrite, AgentTools.Shell], templates[1].Tools);
    }
}
