using Freehand.Agents.Host;
using Freehand.Core.Workflows;
using Freehand.Tts.Audio;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Freehand.Tests;

public sealed class WorkflowSpeechConsoleTests : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("freehand-speech-");
    private readonly McpManager mcp;
    private readonly WorkflowStore store;
    private readonly WorkflowCoordinator coordinator;
    private readonly FakeSpeech speech = new();
    private readonly WorkflowConsole terminal;
    private readonly List<string> lines = [];
    private string Home => Path.Combine(this.root.FullName, "home");
    private string Project => Path.Combine(this.root.FullName, "project");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public WorkflowSpeechConsoleTests()
    {
        Directory.CreateDirectory(this.Project);
        this.mcp = new(new Dictionary<string, McpServerSettings>(), this.Project);
        this.store = new(this.Home, this.Project);
        this.coordinator = new(this.Home, this.Project, new FreehandSettings(),
            () => throw new InvalidOperationException("Для озвучки не требуется модель."), this.mcp);
        this.terminal = new(this.coordinator, this.speech);
    }

    public async ValueTask DisposeAsync()
    {
        await this.terminal.DisposeAsync();
        this.coordinator.Dispose();
        await this.mcp.DisposeAsync();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(this.Home, "details.db"),
            ForeignKeys = true,
        }.ToString());
        SqliteConnection.ClearPool(db);
        this.root.Delete(recursive: true);
    }

    [Fact]
    public async Task Speak_ReadsOnlyQuestionOnDemand_AndNeverSubmitsAnAnswer()
    {
        Assert.Contains("/speak", WorkflowConsole.Commands);
        Assert.Contains("/silence", WorkflowConsole.Commands);
        Assert.Contains("/speak", WorkflowConsole.Help);
        Assert.Contains("/silence", WorkflowConsole.Help);
        Assert.True(this.terminal.Handles("/SPEAK"));
        var run = new WorkflowRun
        {
            Token = Guid.NewGuid().ToString("N"),
            Stage = 2,
            Wait = WaitFor.Question,
            Diagnostic = "diagnostic: 123",
            Interview = InterviewEngine.Start("Создать игру про клетки").SaveState(),
        };
        this.store.Save(run, "Вопрос");
        this.terminal.Restore(this.lines.Add);
        var pending = Assert.IsType<WorkflowSnapshot>(this.terminal.Displayed);
        Assert.Empty(this.speech.Readings);
        await this.terminal.SendAsync("/SPEAK", this.lines.Add, Ct);
        await this.terminal.SpeechCompletion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var spoken = Assert.Single(this.speech.Readings);
        Assert.Contains("игрока", spoken);
        Assert.DoesNotContain("diagnostic", spoken);
        Assert.DoesNotContain("/stop", spoken);
        Assert.Same(pending, this.terminal.Displayed);
        Assert.Equal(pending.RequestId, this.coordinator.Current!.RequestId);
        Assert.Equal(run.Revision, this.store.Load(run.Id)!.Revision);
        this.terminal.ResetSession("next");
        await this.terminal.SendAsync("/speak", this.lines.Add, Ct);
        Assert.Single(this.speech.Readings);
        Assert.Null(this.terminal.Displayed);
    }

    [Fact]
    public async Task Speak_CancellationAndErrorsPreserveBuilderQuestion()
    {
        await this.terminal.SendAsync("/skill-builder", this.lines.Add, Ct);
        await this.terminal.SendAsync("новое", this.lines.Add, Ct);
        var pending = Assert.IsType<WorkflowSnapshot>(this.terminal.Displayed);
        Assert.True(pending.IsBuilder);
        Assert.Empty(this.speech.Readings);
        await this.StartLongReadingAsync();
        Assert.Equal(pending.SpeechText, Assert.Single(this.speech.Readings));
        await this.terminal.SendAsync("/silence", this.lines.Add, Ct);
        await this.terminal.SpeechCompletion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Contains("Озвучка остановлена", this.lines[^1]);
        this.speech.Play = _ => throw new IOException("Служба недоступна.");
        await this.terminal.SendAsync("/speak", this.lines.Add, Ct);
        await this.terminal.SpeechCompletion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Contains("Служба недоступна", this.lines[^1]);
        Assert.Same(pending, this.terminal.Displayed);
        Assert.Equal(pending.RequestId, this.coordinator.Current!.RequestId);
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("reset")]
    [InlineData("ctrl-c")]
    [InlineData("exit")]
    public async Task Speak_InputRemainsAvailable_AndPlaybackStops(string action)
    {
        await this.terminal.SendAsync("/skill-builder", this.lines.Add, Ct);
        await this.terminal.SendAsync("новое", this.lines.Add, Ct);
        var original = this.terminal.Displayed!.RequestId;
        await this.StartLongReadingAsync();
        switch (action)
        {
            case "answer":
                await this.terminal.SendAsync("Окна", this.lines.Add, Ct);
                Assert.NotEqual(original, this.terminal.Displayed!.RequestId);
                break;
            case "reset":
                this.terminal.ResetSession("second");
                Assert.Null(this.terminal.Displayed);
                break;
            case "ctrl-c":
                Assert.True(this.terminal.CancelSpeech());
                Assert.Equal(original, this.terminal.Displayed!.RequestId);
                break;
            case "exit":
                await this.terminal.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
                break;
        }
        await this.terminal.SpeechCompletion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(this.terminal.IsSpeaking);
        Assert.False(this.terminal.CancelSpeech());
    }

    private async Task StartLongReadingAsync()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.speech.Play = token =>
        {
            started.SetResult();
            return Task.Delay(Timeout.Infinite, token);
        };
        await this.terminal.SendAsync("/speak", this.lines.Add, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(this.terminal.IsSpeaking);
    }

    [Fact]
    public async Task Speak_AfterAcceptance_ReadsReportWithoutReopeningTask()
    {
        var report = new VerificationReport([new("T1", "Пройдено", "Пример", "Проверено", "Наблюдение")]);
        var run = new WorkflowRun
        {
            Token = Guid.NewGuid().ToString("N"),
            Stage = 9,
            Wait = WaitFor.Review,
            Baseline = new WorkflowWorkspace(this.Project).Manifest(),
            Versions = { [9] = 1 },
            Documents = { [9] = WorkflowDocument.Encode(report) },
        };
        this.store.Save(run, "Проверка результата");
        this.terminal.Restore(this.lines.Add);
        await this.terminal.SendAsync("/approve", this.lines.Add, Ct);
        Assert.Null(this.terminal.Displayed);
        Assert.Empty(this.speech.Readings);
        var revision = this.store.Load(run.Id, includeClosed: true)!.Revision;
        await this.terminal.SendAsync("/speak", this.lines.Add, Ct);
        await this.terminal.SpeechCompletion.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Contains("Проверено", Assert.Single(this.speech.Readings));
        Assert.Null(this.coordinator.Current);
        Assert.Equal(revision, this.store.Load(run.Id, includeClosed: true)!.Revision);
    }

    private sealed class FakeSpeech : ISpeechOutput
    {
        public List<string> Readings { get; } = [];
        public Func<CancellationToken, Task> Play { get; set; } = _ => Task.CompletedTask;

        public Task SpeakAsync(string text, CancellationToken cancellationToken)
        {
            this.Readings.Add(text);
            return this.Play(cancellationToken);
        }
    }
}
