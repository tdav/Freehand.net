using Freehand.Agents;
using Freehand.Agents.Host;
using Freehand.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Serilog;
using Serilog.Events;
using Xunit;

namespace Freehand.Tests;

/// <summary>Диалог <c>freehand-agents</c> с подставной моделью.</summary>
public sealed class ConversationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("freehand-dialog-").FullName;
    private readonly FakeChatClient model = new();
    private readonly MemorySink sink = new();
    private readonly StringWriter output = new();

    public void Dispose()
    {
        var database = Path.Combine(this.root, "home", "details.db");
        if (File.Exists(database))
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = database,
                ForeignKeys = true,
            }.ToString());
            SqliteConnection.ClearPool(db);
        }

        Directory.Delete(this.root, recursive: true);
    }

    private async Task<Conversation> NewConversation(
        string? sessionFile = null,
        LogEventLevel level = LogEventLevel.Information,
        WorkflowConsole? workflow = null,
        SkillRegistry? skills = null)
    {
        var log = new LoggerConfiguration().MinimumLevel.Is(level).WriteTo.Sink(this.sink).CreateLogger();
        var agent = new FreehandAgent(
            this.model,
            Path.Combine(this.root, "sessions"),
            directory => new AgentOptions { SessionDirectory = directory, WorkingDirectory = this.root });
        var session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
        return new Conversation(agent, session, new Journal(log, "key"), sessionFile, workflow: workflow, skills: skills);
    }

    private IEnumerable<string> Log() => this.sink.Events.Select(e => e.RenderMessage());

    private WorkflowCoordinator NewCoordinator(McpManager mcp)
    {
        var settings = new FreehandSettings
        {
            Provider = "local",
            Providers =
            {
                ["local"] = new()
                {
                    Type = "OpenAI",
                    BaseUrl = "http://localhost:12345/v1",
                    Models = [new() { Id = "model", ContextLimit = 65_536, OutputLimit = 4096 }],
                },
            },
        };
        var work = Directory.CreateDirectory(Path.Combine(this.root, "project")).FullName;
        return new WorkflowCoordinator(Path.Combine(this.root, "home"), work, settings, settings.Resolve, mcp,
            "test-session", _ => this.model);
    }

    [Fact]
    public async Task PlainDialog_EofAndCancellationLeaveReviewPending_ConsoleRestoresItOnce()
    {
        await using var mcp = new McpManager(new Dictionary<string, McpServerSettings>(), this.root);
        string request;
        const string plan = "Уточнить форматы и согласовать экспорт.";
        this.model.Script.Enqueue(_ => FakeChatClient.Reply(plan));
        using (var coordinator = this.NewCoordinator(mcp))
        {
            var plain = new WorkflowConsole(coordinator);
            var conversation = await this.NewConversation(workflow: plain);
            Assert.Equal(0, await conversation.RunDialogAsync(new StringReader("Сделать экспорт.\n"), this.output));
            Assert.Contains(plan, this.output.ToString());
            Assert.Contains("/approve", this.output.ToString());
            Assert.Contains("/return", this.output.ToString());
            request = Assert.IsType<WorkflowSnapshot>(plain.Displayed).RequestId;
            Assert.Equal(request, coordinator.Current!.RequestId);
            Assert.Single(this.model.Requests);
        }

        using var resumed = this.NewCoordinator(mcp);
        var terminal = new WorkflowConsole(resumed);
        var transcript = new List<string>();
        terminal.Restore(transcript.Add);
        Assert.Contains(plan, Assert.Single(transcript));
        Assert.Equal(request, terminal.Displayed!.RequestId);
        Assert.All(WorkflowConsole.Commands, command => Assert.True(terminal.Handles(command)));
        Assert.False(terminal.Handles("/skill demo"));
        Assert.False(terminal.Handles("/models"));
        Assert.False(terminal.Handles("/help"));
        await terminal.SendAsync("/approve", transcript.Add, new CancellationToken(canceled: true));
        Assert.Equal(request, resumed.Current!.RequestId);
        Assert.Equal(request, terminal.Displayed.RequestId);
        var previous = terminal.Displayed.RunId;
        terminal.ResetSession("second-session");
        Assert.Null(terminal.Displayed);
        Assert.Null(resumed.Current);
        await terminal.SendAsync("/resume " + previous, transcript.Add, TestContext.Current.CancellationToken);
        Assert.Equal(request, terminal.Displayed!.RequestId);
        Assert.Single(this.model.Requests);
    }

    [Fact]
    public async Task PlainDialog_BuilderRoundTripAndStaleDecisionDoNotAdvanceOtherClient()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mcp = new McpManager(new Dictionary<string, McpServerSettings>(), this.root);
        using var coordinator = this.NewCoordinator(mcp);
        var plain = new WorkflowConsole(coordinator);
        var conversation = await this.NewConversation(workflow: plain);
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("Подготовить экспорт и проверить формат."));
        var input = new StringReader("/help\nДобавить экспорт\n/skill-builder\n/cancel\n/status\nexit\n");
        Assert.Equal(0, await conversation.RunDialogAsync(input, this.output));
        Assert.Contains("Конструктор навыков", this.output.ToString());
        Assert.Contains("/mail", this.output.ToString());
        Assert.False(plain.Displayed!.IsBuilder);
        using var other = this.NewCoordinator(mcp);
        var paused = await other.HandleAsync("/pause", plain.Displayed.RequestId, ct);
        Assert.NotEqual(plain.Displayed.RequestId, paused.RequestId);
        await plain.SendAsync("/approve", this.output.WriteLine, ct);
        Assert.Equal(paused.RequestId, plain.Displayed.RequestId);
        Assert.Contains(plain.Displayed.Options, o => o.Command == "/resume");
        Assert.Single(this.model.Requests);
    }

    [Fact]
    public async Task PlainDialog_ManualSkillAndSingleTaskKeepExistingAgent()
    {
        await using var mcp = new McpManager(new Dictionary<string, McpServerSettings>(), this.root);
        using var coordinator = this.NewCoordinator(mcp);
        var skill = Directory.CreateDirectory(Path.Combine(this.root, ".agents", "skills", "demo"));
        await File.WriteAllTextAsync(Path.Combine(skill.FullName, "SKILL.md"),
            "---\nname: demo\ndescription: Вывести эхо\n---\nИсполни эхо без изменения текста.",
            TestContext.Current.CancellationToken);
        var skills = SkillRegistry.Discover(this.root, Path.Combine(this.root, "home"), []);
        var conversation = await this.NewConversation(workflow: new WorkflowConsole(coordinator), skills: skills);
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("пример"));
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("пакет"));
        await conversation.RunDialogAsync(new StringReader("/skills\n/skill demo пример\n"), this.output);
        Assert.Contains("/demo", this.output.ToString());
        Assert.Contains(this.model.Requests.Single().Messages, m => m.Text.Contains("Исполни эхо", StringComparison.Ordinal));
        Assert.Equal(0, await conversation.RunTaskAsync("Одна задача", this.output));
        Assert.Contains("пакет", this.output.ToString());
        Assert.Null(coordinator.Current);
    }

    [Fact]
    public void ConsoleFormatting_PreservesLongDocumentsAndRemovesTerminalControls()
    {
        var doc = new string('Я', 12000);
        var text = WorkflowConsole.Format(new WorkflowSnapshot("id", "request", "Этап", "planner",
            $"\u001b[2J\a{doc}\r\nПоследняя строка", []));
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('\a', text);
        Assert.Contains(doc + "\nПоследняя строка", text);
    }

    [Fact]
    public void FullScreenConsole_PagesLongEvidenceWithoutDroppingLinesOrSplittingSurrogatePairs()
    {
        var pages = WorkflowConsole.Paginate("План\n1234🚀\n\nДалее\n/stop", 6, 2);
        Assert.Equal(["План\n1234", "🚀\n", "Далее\n/stop"], pages);
        Assert.Equal(["Кратко"], WorkflowConsole.Paginate("Кратко", 80, 24));
    }

    [Fact]
    public async Task Dialog_TwoTasks_ShareOneSession_EmptyLineSkipped_ExitIsZero()
    {
        var conversation = await this.NewConversation();
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("ответ один"));
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("ответ два"));

        var code = await conversation.RunDialogAsync(new StringReader("первая задача\n\n   \nвторая задача\nexit\nлишняя\n"), this.output);

        Assert.Equal(0, code);
        Assert.Equal(2, this.model.Requests.Count);
        var second = this.model.Requests[1].Messages.Select(m => m.Text).ToList();
        Assert.Contains("первая задача", second);
        Assert.Contains("ответ один", second);
        Assert.Contains("вторая задача", second);
        // Итог виден в журнале и не повторяется в выводе: там только приглашения.
        Assert.Contains("ответ два", this.Log());
        Assert.DoesNotContain("ответ", this.output.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("/exit\n")]
    [InlineData(" quit \n")]
    public async Task Dialog_EndOfInputOrExit_ReturnsZeroWithoutCallingModel(string input)
    {
        var conversation = await this.NewConversation();

        Assert.Equal(0, await conversation.RunDialogAsync(new StringReader(input), this.output));
        Assert.Empty(this.model.Requests);
    }

    [Fact]
    public async Task Dialog_FailedTask_IsReportedInOneLine_AndDialogContinues()
    {
        var conversation = await this.NewConversation();
        this.model.Script.Enqueue(_ => throw new HttpRequestException("сервер недоступен"));
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("жив"));

        var code = await conversation.RunDialogAsync(new StringReader("первая\nвторая\n"), this.output);

        Assert.Equal(0, code);
        Assert.Equal(2, this.model.Requests.Count);
        Assert.Contains("freehand-agents: ошибка: сервер недоступен", this.Log());
        Assert.Contains("жив", this.Log());
    }

    [Fact]
    public async Task Dialog_CancelledTask_ReturnsToPrompt()
    {
        var conversation = await this.NewConversation();
        Assert.False(conversation.CancelCurrent());   // на приглашении отменять нечего — Ctrl+C завершает программу
        this.model.Script.Enqueue(_ =>
        {
            Assert.True(conversation.CancelCurrent());
            return FakeChatClient.Call(Shell.Detect().Name, "echo hi");
        });
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("дальше"));

        var code = await conversation.RunDialogAsync(new StringReader("первая\nвторая\n"), this.output);

        Assert.Equal(0, code);
        Assert.Contains("freehand-agents: прервано.", this.Log());
        Assert.Contains("дальше", this.Log());
    }

    [Fact]
    public async Task Dialog_SavesSessionAfterEachTask()
    {
        var file = Path.Combine(this.root, "session.json");
        var conversation = await this.NewConversation(file);
        var savedBeforeSecondTask = false;
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("один"));
        this.model.Script.Enqueue(_ =>
        {
            savedBeforeSecondTask = File.Exists(file);
            return FakeChatClient.Reply("два");
        });

        await conversation.RunDialogAsync(new StringReader("первая\nвторая\n"), this.output);

        Assert.True(savedBeforeSecondTask);
    }

    [Fact]
    public async Task Dialog_QuietJournal_PrintsResultToOutput()
    {
        var conversation = await this.NewConversation(level: LogEventLevel.Warning);
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("итог виден"));

        await conversation.RunDialogAsync(new StringReader("задача\n"), this.output);

        Assert.Contains("итог виден", this.output.ToString());
    }

    [Fact]
    public async Task SingleTask_WritesResult_AndReturnsFailureCode()
    {
        var conversation = await this.NewConversation();
        this.model.Script.Enqueue(_ => FakeChatClient.Reply("готово"));

        Assert.Equal(0, await conversation.RunTaskAsync("задача", this.output));
        Assert.Equal("готово" + Environment.NewLine, this.output.ToString());
        Assert.Equal(1, await conversation.RunTaskAsync("сценарий исчерпан", this.output));
    }
}
