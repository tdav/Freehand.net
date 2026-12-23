using Freehand.Agents.Host;
using Freehand.Core.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Xunit;
using static Freehand.Core.Workflows.WorkflowDocument;

namespace Freehand.Tests;

public sealed class WorkflowEndToEndTests : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("freehand-e2e-");
    private readonly FakeChatClient model = new();
    private readonly McpManager mcp;
    private readonly FreehandSettings settings = new();
    private string Home => Path.Combine(root.FullName, "home");
    private string Project => Path.Combine(root.FullName, "project");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Specification Spec = new([new("T1", "acceptance", "OK", "write", "read", "text")]);
    private static readonly WorkItem First = new("A", ["T1"], [], ["hello.txt"], "write", "read", "OK", "fix");
    private static readonly VerificationReport Pass = new([new("T1", "Пройдено", "OK", "OK", "hello.txt")]);

    public WorkflowEndToEndTests()
    {
        Directory.CreateDirectory(Project);
        mcp = new(new Dictionary<string, McpServerSettings>(), Project);
    }

    public async ValueTask DisposeAsync()
    {
        await mcp.DisposeAsync();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Home, "details.db"), ForeignKeys = true }.ToString());
        SqliteConnection.ClearPool(db);
        root.Delete(recursive: true);
    }

    private WorkflowCoordinator Open() => new(Home, Project, settings,
        () => new("test", FreehandSettings.Types[0], new("local", "fake", new("http://localhost:8000")), 65536, 4000, true),
        mcp, clientFactory: _ => model);

    private void Reply(string value) => model.Script.Enqueue(_ => FakeChatClient.Reply(value));

    private void Call(string name, string key, object value) =>
        model.Script.Enqueue(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent(Guid.NewGuid().ToString("N"), name, new Dictionary<string, object?> { [key] = value })]))
        { FinishReason = ChatFinishReason.ToolCalls });

    [Fact]
    public async Task NineStages_ResumeInterview_RequireVersionedApprovals_AndInspectWrittenFile()
    {
        Reply("Предварительный план");
        Reply("""{"next":"acceptance","text":"Как проверить файл?"}""");
        Reply(Encode(new ResearchReport([new("Среда", "1", [], "Нет источников")])));
        Reply(Encode(Spec));
        Reply(Encode(Pass));
        Reply(Encode(new ImplementationPlan([First])));
        Reply(Encode(Pass));
        Reply(Encode(new WorkResult("Создано", [new("hello.txt", "OK")])));
        Call("read_file", "path", "hello.txt");
        Reply(Encode(Pass));
        using var first = Open();
        var snapshot = await first.HandleAsync("Создать файл с приветствием", cancellationToken: Ct);
        Assert.Contains("Предварительный план", snapshot.Text);
        var original = snapshot.RequestId;
        var waiting = await first.HandleAsync("да", original, Ct);
        Assert.Equal(original, waiting.RequestId);
        snapshot = await first.HandleAsync("/approve", original, Ct);
        Assert.Contains("Как проверить файл", snapshot.Text);
        Assert.Equal(2, model.Requests.Count);

        using var second = Open();
        Assert.Equal(snapshot.RequestId, second.Current!.RequestId);
        var stale = await second.HandleAsync("/return плохой план", original, Ct);
        Assert.Equal(snapshot.RequestId, stale.RequestId);
        var builder = await second.HandleAsync("/skill-builder", snapshot.RequestId, Ct);
        Assert.True(builder.IsBuilder);
        var reference = await second.HandleAsync("роли", builder.RequestId, Ct);
        Assert.True(reference.IsBuilder);
        foreach (var role in RoleCatalog.Names) Assert.Contains(role, reference.Text);
        Assert.Equal(builder.RequestId, reference.RequestId);
        snapshot = await first.HandleAsync("/cancel", builder.RequestId, Ct);
        Assert.Contains("Как проверить файл", snapshot.Text);
        snapshot = await second.HandleAsync("Файл hello.txt содержит OK", snapshot.RequestId, Ct);

        async Task Approve(int stage)
        {
            Assert.Equal(stage, snapshot.StageNumber);
            Assert.True(snapshot.Options.Any(o => o.Command == "/approve"), snapshot.Text);
            snapshot = await second.HandleAsync("/approve", snapshot.RequestId, Ct);
        }
        for (var i = 2; i <= 7; i++) await Approve(i);
        Assert.False(File.Exists(Path.Combine(Project, "hello.txt")));
        Assert.Contains("/allow", snapshot.Text);
        var invalid = await second.HandleAsync("/approve", snapshot.RequestId, Ct);
        Assert.Equal(snapshot.RequestId, invalid.RequestId);
        snapshot = await second.HandleAsync("/allow", snapshot.RequestId, Ct);
        Assert.Equal("OK", File.ReadAllText(Path.Combine(Project, "hello.txt")));
        await Approve(8);
        await Approve(9);
        Assert.True(snapshot.Completed);
        Assert.Empty(model.Script);
        Assert.Null(first.Current);
        var history = await first.HandleAsync("/history", cancellationToken: Ct);
        Assert.Contains("Принята версия", history.Text);
        Assert.DoesNotContain(model.Requests.SelectMany(r => r.Options?.Tools ?? []), t => t.Name is "bash" or "pwsh" or "delegate_task");
    }

    [Fact]
    public async Task Interview_DuplicateEditAnswersCurrentQuestion_AndOldCardCannotAnswerNext()
    {
        Reply("Запланировать игру про клетки.");
        Reply("""{"next":"gameplay","text":"Какие действия игрока нужны?"}""");
        Reply("""{"next":"acceptance","text":"Как проверить результат?"}""");
        using var first = Open();
        var plan = await first.HandleAsync("Создай игру про клетки", cancellationToken: Ct);
        var game = await first.HandleAsync("/approve", plan.RequestId, Ct);
        Assert.Contains("[gameplay]", game.Text);
        Assert.True(game.IsQuestion);
        Assert.Equal("[gameplay] Какие действия игрока нужны?", game.SpeechText);
        Assert.DoesNotContain(game.Options, option => option.Command.Trim() == "/edit");
        var next = await first.HandleAsync("/edit /edit Выбор предоставляю тебе. Нужны макроорганизмы.", game.RequestId, Ct);
        Assert.NotEqual(game.RequestId, next.RequestId);
        Assert.Contains("[acceptance]", next.Text);
        Assert.DoesNotContain("/edit", next.DisplayText);
        var prior = Assert.Single(next.EditableAnswers!, x => x.Key == "gameplay");
        Assert.Equal("Какие действия игрока нужны?", prior.Question);
        Assert.Equal("Выбор предоставляю тебе. Нужны макроорганизмы.", prior.Value);
        using var second = Open();
        Assert.Equal(next.RequestId, second.Current!.RequestId);
        var stale = await second.HandleAsync("Дубль", game.RequestId, Ct);
        Assert.Equal(next.RequestId, stale.RequestId);
        var summary = await second.HandleAsync("Проверим развитие двух клеток", next.RequestId, Ct);
        Assert.Contains("Решения интервью", summary.Text);
        Assert.False(summary.IsQuestion);
        Assert.Contains("Решения интервью", summary.SpeechText);
        Assert.DoesNotContain("/approve", summary.SpeechText);
        Assert.DoesNotContain("токенов", summary.SpeechText);
        Assert.Contains(prior.Value, summary.Text);
        Assert.DoesNotContain("Дубль", summary.Text);
        Assert.Contains(summary.Options, o => o.Command == "/approve");
        Assert.Empty(model.Script);
    }

    [Fact]
    public async Task Interview_SavedBeforeEditForm_FirstAnswerAfterUpgradeIsApplied()
    {
        Reply("План игры");
        Reply("""{"next":"gameplay","text":"Какие действия игрока нужны?"}""");
        Reply("""{"next":"acceptance","text":"Как проверить результат?"}""");
        using var old = Open();
        var plan = await old.HandleAsync("Создай игру про клетки", cancellationToken: Ct);
        var question = await old.HandleAsync("/approve", plan.RequestId, Ct);
        var store = new WorkflowStore(Home, Project);
        var run = store.Load(question.RunId)!;
        run.Token = Guid.NewGuid().ToString("N");
        var prompt = "[gameplay] Какие действия игрока нужны?\n" +
            "Ответьте своими словами. Для исправления используйте /edit ключ новый ответ.\n\n" +
            "/edit  · Изменить ответ   /stop · Остановить\n" + run.Diagnostic!.Split('\n')[0].TrimEnd();
        var bridge = new HumanInputBridge(Path.Combine(store.DirectoryPath, "input"));
        await bridge.PauseAsync(run.Token, prompt, Ct);
        store.Save(run, "Сохранено до обновления");
        using var upgraded = Open();
        var next = await upgraded.HandleAsync("/edit Выбор предоставляю тебе", run.Token, Ct);
        Assert.Contains("[acceptance]", next.SpeechText);
        Assert.Equal("Выбор предоставляю тебе", Assert.Single(next.EditableAnswers!).Value);
        Assert.Empty(model.Script);
    }

    [Fact]
    public async Task Interview_RepeatedClosedTopicFallsBackToNextOpenQuestion()
    {
        Reply("План игры.");
        Reply("""{"next":"gameplay","text":"Какие действия игрока нужны?"}""");
        for (int i = 0; i < 3; i++) Reply("""{"next":"gameplay"}""");
        using var flow = Open();
        var plan = await flow.HandleAsync("Спланируй игру про клетки. Спроси про acceptance позднее.", cancellationToken: Ct);
        var first = await flow.HandleAsync("/approve", plan.RequestId, Ct);
        var next = await flow.HandleAsync("Выбор предоставляю тебе", first.RequestId, Ct);
        Assert.True(next.IsQuestion, next.Text);
        Assert.Contains("[acceptance]", next.SpeechText);
        Assert.NotEqual(first.RequestId, next.RequestId);
        Assert.Equal("Выбор предоставляю тебе", Assert.Single(next.EditableAnswers!).Value);
        Assert.Empty(model.Script);
    }

    [Fact]
    public async Task Mailbox_PlannerCannotWaitForFutureStage_ButCanLeaveNote()
    {
        foreach (var kind in new[] { "request", "note" })
            model.Script.Enqueue(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent(Guid.NewGuid().ToString("N"), "send_mail", new Dictionary<string, object?>
                {
                    ["to"] = "interviewer", ["kind"] = kind, ["message"] = "Уточни действия игрока"
                })])) { FinishReason = ChatFinishReason.ToolCalls });
        Reply("План игры.");
        using var flow = Open();
        var plan = await flow.HandleAsync("Спланируй игру про клетки", cancellationToken: Ct);
        Assert.Contains(plan.Options, option => option.Command == "/approve");
        var message = Assert.Single(new SqliteMailbox(new(Home, Project), plan.RunId).Read());
        Assert.Equal("note", message.Kind);
        Assert.Equal("interviewer", message.Recipient);
    }

    [Fact]
    public async Task Mailbox_ResearchUsesSameSlot_AndKeepsAnswerAcrossRestart()
    {
        settings.Coordinator.MaxConcurrentLocalRequests = 1;
        Call("ask_researcher", "question", "Версия библиотеки?");
        Reply(Encode(new ResearchReport([new("Версия", "1", [], "Нет источников")])));
        Reply("План после исследования");
        using var first = Open();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var snapshot = await first.HandleAsync("Подготовить новый пример", cancellationToken: timeout.Token);
        Assert.Contains("План после исследования", snapshot.Text);
        using var second = Open();
        var mail = await second.HandleAsync("/mail", snapshot.RequestId, Ct);
        Assert.Contains("Версия библиотеки?", mail.Text);
        Assert.Contains("нет подтверждений", mail.Text);
        var messages = new SqliteMailbox(new(Home, Project), snapshot.RunId).Read();
        var question = Assert.Single(messages, m => m.Kind == "question");
        var answer = Assert.Single(messages, m => m.ReplyTo == question.Id);
        Assert.True(question.Resolved);
        Assert.True(answer.Delivered);
        Assert.Equal(1, mail.StageNumber);
    }

    [Fact]
    public async Task ParallelWork_ReplaysOneWrite_AndDetectsUserChange()
    {
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun { Stage = 8 };
        run.Versions.Add(6, 10);
        store.Save(run, "start");
        var ws = new WorkflowWorkspace(Project);
        var b = First with { Id = "B", Files = ["other.txt"] };
        var c = First with { Id = "C", DependsOn = ["A", "B"] };
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        async Task<WorkResult> Prepare(WorkItem item, IReadOnlyDictionary<string, PreparedFile> overlay, CancellationToken ct)
        {
            if (item.Id != "C")
            {
                if (Interlocked.Increment(ref starts) == 2) joined.SetResult();
                await joined.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }
            else Assert.Equal(2, overlay.Count);
            return new(item.Id, [new(item.Files.Single(), item.Id)]);
        }
        var work = await ws.PrepareAsync(store, run, new([First, b, c]), 2, Prepare, Ct);
        ws.Apply(store, run, work, Ct);
        var path = Path.Combine(Project, "hello.txt");
        Assert.Equal("C", File.ReadAllText(path));
        using (var db = store.Open())
        using (var cmd = WorkflowStore.Sql(db, "UPDATE wf_effects SET done=0"))
            cmd.ExecuteNonQuery();
        var time = File.GetLastWriteTimeUtc(path);
        ws.Apply(store, run, work, Ct);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        File.WriteAllText(path, "ручная правка");
        Assert.Throws<IOException>(() => ws.Apply(store, run, work, Ct));
        Assert.Equal("ручная правка", File.ReadAllText(path));
        Assert.Throws<ArgumentException>(() => ws.Resolve("../other"));
    }

    [Fact]
    public void MissingRequirement_Cycle_UnverifiedResult_AndCopiedSourcesCannotPass()
    {
        Assert.Throws<InvalidDataException>(() => TraceabilityValidator.Validate(new ImplementationPlan([]), Spec));
        Assert.Throws<InvalidDataException>(() => TraceabilityValidator.Validate(new ImplementationPlan([First with { DependsOn = ["A"] }]), Spec));
        Assert.False(TraceabilityValidator.Passed(new([Pass.Checks[0] with { Status = "Не проверено" }]), Spec));
        Assert.False(TraceabilityValidator.Passed(new([]), Spec));
        var source = new Source("one", "original", "2026", "1", "result");
        var claim = new Claim("feature", "1", [source,source with { Url="two" },source with { Url="three" },
            source with { Url="old", Version="0",Origin="old" }], "ограничение");
        Assert.Contains("источников: 1", EvidenceLedger.Describe(claim, new HashSet<string> { "one", "two", "three", "old" }));
    }

    [Fact]
    public async Task CorruptCheckpoint_RepublishesWithoutAcceptingAnAnswer()
    {
        Reply("Основной план");
        using var first = Open();
        var card = await first.HandleAsync("Создать файл с приветствием", cancellationToken: Ct);
        var point = Assert.Single(Directory.GetFiles(Path.Combine(Home, "workflows", "input")));
        File.WriteAllText(point, "{");
        using var second = Open();
        var restored = await second.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Contains("запрос восстановлен", restored.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, restored.StageNumber);
        Assert.NotEqual(card.RequestId, restored.RequestId);
        Assert.Single(model.Requests);
        Reply("""{"next":"acceptance","text":"Как проверить файл?"}""");
        var next = await second.HandleAsync("/approve", restored.RequestId, Ct);
        Assert.Equal(2, next.StageNumber);
        Assert.Equal(2, model.Requests.Count);
    }

    [Fact]
    public async Task SimultaneousOppositeDecisions_CannotBothExecute()
    {
        Reply("Первый план");
        Reply("""{"next":"acceptance","text":"Как проверить файл?"}""");
        using var first = Open();
        using var second = Open();
        var start = await first.HandleAsync("Создать файл с приветствием", cancellationToken: Ct);
        Assert.Equal(start.RequestId, second.Current?.RequestId);
        await Task.WhenAll(
            Task.Run(() => first.HandleAsync("/approve", start.RequestId, Ct), Ct),
            Task.Run(() => second.HandleAsync("/return Исправить", start.RequestId, Ct), Ct));
        Assert.Equal(2, model.Requests.Count);
        Assert.Equal(first.Current?.RequestId, second.Current?.RequestId);
        Assert.NotEqual(start.RequestId, first.Current?.RequestId);
    }

    [Fact]
    public async Task RejectedSpecification_BlocksPlan_UntilAuthorAndVerifierResubmit()
    {
        Reply("План");
        Reply(Encode(new ResearchReport([new("Среда", "1", [], "Нет источников")])));
        Reply(Encode(Spec));
        Reply(Encode(new VerificationReport([Pass.Checks[0] with { Status = "Нарушено", Actual = "Потеряно решение" }])));
        Reply(Encode(Spec));
        Reply(Encode(Pass));
        using var flow = Open();
        var card = await flow.HandleAsync("Создать новый файл. Проверка: файл содержит OK", cancellationToken: Ct);
        for (int i = 1; i <= 4; i++) card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(5, card.StageNumber);
        Assert.Contains("Нарушено", card.Text);
        var blocked = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(card.RequestId, blocked.RequestId);
        card = await flow.HandleAsync("/return Добавить пропуск", blocked.RequestId, Ct);
        Assert.Equal(4, card.StageNumber);
        card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Contains("Пройдено", card.Text);
        Assert.Equal(5, card.StageNumber);
        var mail = new SqliteMailbox(new(Home, Project), card.RunId);
        Assert.Equal(2, mail.Read("verifier").Count(m => m.Sender == "specifier"));
    }

    [Fact]
    public async Task Return_LongSpecification_AuthorCanReadTailUntilNextApproval()
    {
        const string tail = "LAST-REQUIREMENT-EVIDENCE";
        var previous = new Specification([Spec.Requirements[0] with { Expected = new string('x', 6100), Evidence = tail }]);
        Reply("План");
        Reply(Encode(new ResearchReport([new("Среда", "1", [], "Нет источников")])));
        Reply(Encode(previous));
        Reply(Encode(Pass));
        Call("read_feedback", "offset", 6000);
        Reply(Encode(Spec));
        Reply(Encode(Pass));
        using var flow = Open();
        var card = await flow.HandleAsync("Создать новый файл. Проверка: файл содержит OK", cancellationToken: Ct);
        for (int i = 1; i <= 4; i++) card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(5, card.StageNumber);
        Assert.DoesNotContain(model.Requests.SelectMany(r => r.Options?.Tools ?? []), t => t.Name == "read_feedback");

        card = await flow.HandleAsync("/return 4 Уточнить результат", card.RequestId, Ct);
        Assert.Equal(4, card.StageNumber);
        var prompt = string.Join("\n", model.Requests[^2].Messages.Select(m => m.Text));
        Assert.Contains("Уточнить результат", prompt);
        Assert.Contains("следующая позиция 6000", prompt);
        Assert.Contains("read_feedback", prompt);
        Assert.DoesNotContain(tail, prompt);
        var result = Assert.Single(model.Requests[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Contains(tail, result.Result?.ToString());

        card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(5, card.StageNumber);
        Assert.DoesNotContain(model.Requests[^1].Options?.Tools ?? [], t => t.Name == "read_feedback");
        Assert.Empty(model.Script);
    }

    [Fact]
    public async Task Verifier_CanInspectReceipts_WithoutReadingPrivateMailOrChangingDelivery()
    {
        Reply("План");
        Reply(Encode(new ResearchReport([new("Среда", "1", [], "Нет источников")])));
        Reply(Encode(Spec));
        Call("read_mail_receipts", "offset", 0);
        Reply(Encode(Pass));
        using var flow = Open();
        var card = await flow.HandleAsync("Создать новый файл. Проверка: файл содержит OK", cancellationToken: Ct);
        for (int i = 1; i <= 3; i++) card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(4, card.StageNumber);
        Assert.DoesNotContain(model.Requests.SelectMany(r => r.Options?.Tools ?? []), t => t.Name == "read_mail_receipts");
        var store = new WorkflowStore(Home, Project);
        var other = new WorkflowRun();
        store.Save(other, "other");
        var foreign = new SqliteMailbox(store, other.Id).Send(1, "planner", "coder", "note", "private", "other");
        var box = new SqliteMailbox(store, card.RunId);
        var question = box.Send(3, "planner", "researcher", "question", "private question", "private operation");
        box.Read("researcher");
        var answer = box.Send(3, "researcher", "planner", "answer", "private answer", "private reply", question);
        card = await flow.HandleAsync("/approve", card.RequestId, Ct);
        Assert.Equal(5, card.StageNumber);
        Assert.Contains(model.Requests.SelectMany(r => r.Options?.Tools ?? []), t => t.Name == "read_mail_receipts");
        var result = Assert.Single(model.Requests[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        var metadata = result.Result?.ToString();
        Assert.Contains(question, metadata);
        Assert.Contains(answer, metadata);
        Assert.DoesNotContain(foreign, metadata);
        Assert.DoesNotContain("private", metadata);
        var receipts = box.ReadReceipts();
        Assert.Contains(new MailReceipt(question, 3, "planner", "researcher", "question", null, true, true), receipts);
        Assert.Contains(new MailReceipt(answer, 3, "researcher", "planner", "answer", question, false, false), receipts);
        Assert.False(Assert.Single(box.Read(), m => m.Id == answer).Delivered);
    }

    [Fact]
    public async Task MailDelivery_DeduplicatesAndDetectsCyclesAcrossConnections()
    {
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun();
        store.Save(run, "test");
        var first = new SqliteMailbox(store, run.Id);
        var id = first.Send(1, "coder/A", "coder/B", "request", "format?", "op");
        var second = new SqliteMailbox(new(Home, Project), run.Id);
        Assert.Equal(id, second.Send(1, "coder/A", "coder/B", "request", "format?", "op"));
        Assert.Single(second.Read("coder/B"));
        Assert.Empty(first.Read("coder/C"));
        second.Send(1, "coder/B", "coder/A", "request", "wait", "other");
        Assert.Contains("Блокировка", await first.WaitAsync("coder/A", id, TimeSpan.FromSeconds(1), Ct));
        Assert.Throws<ArgumentException>(() => second.Send(2, "coder/B", "coder/A", "decision", "ok", "new", id));
        second.Send(1, "coder/B", "coder/A", "decision", "ok", "response", id);
        Assert.Equal("ok", await first.WaitAsync("coder/A", id, TimeSpan.FromSeconds(1), Ct));
        Assert.True(Assert.Single(second.Read("coder/B")).Resolved);
    }

    [Theory]
    [InlineData("[mcp-search api/v1/fetch HTTP 404 Not Found] no page", false)]
    [InlineData("{\"error\":\"upstream failed\",\"content\":\"body\"}", false)]
    [InlineData("{\"text\":\" \"}", false)]
    [InlineData("{\"data\":{\"markdown\":\"Read successfully\"}}", true)]
    [InlineData("{\"title\":\"Leap Years\",\"content_markdown\":\"# Leap Years\\n\\nThe rule\",\"truncated\":false}", true)]
    [InlineData("{\"title\":\"Leap Years\",\"content_markdown\":\"  \",\"char_count\":0}", false)]
    [InlineData("{\"error\":\"HTTP 404\",\"content_markdown\":\"Not found\"}", false)]
    public void OnlyRetrievedSourceMaterialIsEvidence(string body, bool read) =>
        Assert.Equal(read, WorkflowCoordinator.IsReadableSource(body));

    [Fact]
    public void ConflictInSecondFilePreventsWritingFirst()
    {
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun { Stage = 8 };
        run.Versions[6] = 2;
        store.Save(run, "initial");
        var ws = new WorkflowWorkspace(Project);
        var updates = new PreparedWork([new("a.txt", "-", "A"), new("b.txt", "-", "B")], []);
        File.WriteAllText(Path.Combine(Project, "b.txt"), "changed");
        Assert.Throws<IOException>(() => ws.Apply(store, run, updates, Ct));
        Assert.False(File.Exists(Path.Combine(Project, "a.txt")));
        Assert.Equal("changed", File.ReadAllText(Path.Combine(Project, "b.txt")));
    }

    [Fact]
    public async Task WrongFileEvidenceCannotPassEvenWithPositiveModelVerdict()
    {
        File.WriteAllText(Path.Combine(Project, "README.md"), "irrelevant");
        File.WriteAllText(Path.Combine(Project, "hello.txt"), "OK");
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun { Stage = 9, Wait = WaitFor.Failed, Token = "test", Baseline = new WorkflowWorkspace(Project).Manifest() };
        run.Documents[4] = Encode(Spec);
        run.Documents[6] = Encode(new ImplementationPlan([First]));
        store.Save(run, "start");
        Call("read_file", "path", "README.md");
        Reply(Encode(Pass));
        using var coord = Open();
        var report = await coord.HandleAsync("/retry", run.Token, Ct);
        Assert.Contains("Не прочитаны файлы шага", report.Text);
        Assert.DoesNotContain("/approve", report.Text);
        Call("read_file", "path", "hello.txt");
        Reply(Encode(Pass));
        var next = await coord.HandleAsync("/retry", report.RequestId, Ct);
        Assert.Contains("/approve", next.Text);
        File.WriteAllText(Path.Combine(Project, "hello.txt"), "changed");
        var blocked = await coord.HandleAsync("/approve", next.RequestId, Ct);
        Assert.Contains("Файлы изменились", blocked.Text);
        Assert.False(blocked.Completed);
    }

    [Fact]
    public async Task DependentWorkerSeesStagedTextEvenWithDifferentPathSeparator()
    {
        Directory.CreateDirectory(Path.Combine(Project, "src"));
        var first = First with { Files = ["src/text.txt"] };
        var second = First with { Id = "B", Files = [@"src\text.txt"], DependsOn = ["A"] };
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun { Stage = 8, Wait = WaitFor.Failed, Token = "test" };
        run.Versions[6] = 1;
        run.Documents[6] = Encode(new ImplementationPlan([first, second]));
        store.Save(run, "start");
        Reply(Encode(new WorkResult("A", [new("src/text.txt", "first draft")])));
        Call("read_file", "path", @"src\text.txt");
        model.Script.Enqueue(messages =>
        {
            Assert.Contains(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>(),
                c => c.Result?.ToString()?.Contains("first draft") == true);
            return FakeChatClient.Reply(Encode(new WorkResult("B", [new(@"src\text.txt", "second draft")])));
        });
        using var coordinator = Open();
        var card = await coordinator.HandleAsync("/retry", run.Token, Ct);
        Assert.Contains("second draft", card.Text);
        Assert.Contains("/allow", card.Text);
        Assert.False(File.Exists(Path.Combine(Project, "src", "text.txt")));
    }

    [Fact]
    public async Task Verification_RefusesCopyThatDiffersFromApprovedVersion()
    {
        var workspace = new WorkflowWorkspace(Project);
        var version = workspace.Manifest();
        File.WriteAllText(Path.Combine(Project, "unexpected.txt"), "differs");
        var plan = new ImplementationPlan([First with { Check = "dotnet build" }]);
        await Assert.ThrowsAsync<IOException>(() => workspace.VerifyAsync(plan, version, Ct));
    }

    [Fact]
    public async Task InterruptedCommand_RequiresFreshPermission_AndRunsInACopy()
    {
        settings.Harness.AutoApproveAllTools = true;
        File.WriteAllText(Path.Combine(Project, "example.csproj"), """
            <Project DefaultTargets="Build">
              <Target Name="Restore" />
              <Target Name="Build">
                <WriteLinesToFile File="verification-marker.txt" Lines="test" />
                <Error Text="expected test failure" />
              </Target>
            </Project>
            """);
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun
        {
            Stage = 9,
            Wait = WaitFor.Running,
            Token = "test",
            VerificationStarted = true,
            Baseline = new WorkflowWorkspace(Project).Manifest()
        };
        run.Documents[4] = Encode(Spec);
        run.Documents[6] = Encode(new ImplementationPlan([First with { Check = "dotnet build" }]));
        store.Save(run, "interrupted");
        Reply(Encode(Pass));
        using var coord = Open();
        var consent = await coord.HandleAsync("/retry", run.Token, Ct);
        Assert.Contains("/allow", consent.Text);
        Assert.Empty(model.Requests);
        var result = await coord.HandleAsync("/allow", consent.RequestId, Ct);
        Assert.True(result.Text.Contains("expected test failure"), result.Text);
        Assert.Contains($"Версия временной копии по тем же путям и SHA256 файлов: {run.Baseline}", result.Text);
        Assert.DoesNotContain("/approve", result.Text);
        Assert.False(File.Exists(Path.Combine(Project, "verification-marker.txt")));
    }

    [Fact]
    public void RequestRequiresAgreement_NotJustAReadOrAnUnrelatedReply()
    {
        var store = new WorkflowStore(Home, Project);
        var run = new WorkflowRun();
        store.Save(run, "start");
        var box = new SqliteMailbox(store, run.Id);
        var id = box.Send(1, "coder/A", "coder/B", "request", "Contract 1", "a");
        Assert.Single(box.Read("coder/B"));
        Assert.Throws<InvalidOperationException>(() => box.RequireDecisions("coder/A", 1));
        box.Send(1, "coder/B", "coder/A", "answer", "Acknowledged", "b", id);
        Assert.Throws<InvalidOperationException>(() => box.RequireDecisions("coder/A", 1));
        box.Send(1, "coder/B", "coder/A", "decision", "AGREE Contract 1", "c", id);
        box.RequireDecisions("coder/A", 1);
    }
}
