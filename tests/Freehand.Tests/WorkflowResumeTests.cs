using Freehand.Agents;
using Freehand.Agents.Host;
using Xunit;

namespace Freehand.Tests;

public sealed class WorkflowResumeTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("freehand-input-");

    public void Dispose() => this.directory.Delete(recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestPort_ReopensAfterRestart_AndKeepsTheOriginalCheckpoint(bool review)
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = new HumanInputBridge(this.directory.FullName);
        const string id = "project/1:stage/5:revision/2";
        const string question = "Какие условия нужно изменить?";
        Assert.Equal(question, await bridge.PauseAsync(id, question, ct, review));
        var file = Assert.Single(this.directory.GetFiles("*.json"));
        var original = await File.ReadAllBytesAsync(file.FullName, ct);
        var restored = new HumanInputBridge(this.directory.FullName);
        Assert.Equal(question, await restored.PauseAsync(id, question, ct, review));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restored.PauseAsync(id, question, ct, !review));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restored.PauseAsync(id, "Другой вопрос?", ct, review));
        const string answer = "Нужен экспорт в SVG.\nОба остальных формата остаются.";
        Assert.Equal(answer, await restored.ResumeAsync(id, answer, ct));
        Assert.Equal(answer, await bridge.ResumeAsync(id, answer, ct));
        Assert.Equal(original, await File.ReadAllBytesAsync(file.FullName, ct));
        Assert.Single(this.directory.GetFiles());
    }

    [Fact]
    public async Task RequestPort_RejectsAnotherRequestsCheckpoint_AndEmptyOrCancelledResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        var bridge = new HumanInputBridge(this.directory.FullName);
        await bridge.PauseAsync("A", "Вопрос?", ct);
        var first = Assert.Single(this.directory.GetFiles());
        await bridge.PauseAsync("B", "Утвердить?", ct, isReview: true);
        var second = Assert.Single(this.directory.GetFiles(), file => file.Name != first.Name);
        File.Copy(first.FullName, second.FullName, overwrite: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => bridge.ResumeAsync("B", "Да", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => bridge.ResumeAsync("A", " ", ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            bridge.ResumeAsync("A", "Да", new CancellationToken(canceled: true)));
        Assert.Equal("Нет", await bridge.ResumeAsync("A", "Нет", ct));
    }

    [Fact]
    public async Task LoopAgent_RetriesOnlyQuestionPreparation_AndDoesNotCallTheModelWhileWaiting()
    {
        var ct = TestContext.Current.CancellationToken;
        using var model = new FakeChatClient();
        model.Script.Enqueue(_ => FakeChatClient.Reply("Недостаточно информации."));
        model.Script.Enqueue(_ => FakeChatClient.Reply("Какой формат нужен?"));
        using var agent = new FreehandHarnessAgent(model, new FreehandHarnessOptions
        {
            WorkingDirectory = this.directory.FullName,
            ContextWindow = 32_000,
            MaxOutputTokens = 2_000,
            EnableFileAccess = false,
            EnableFileMemory = false,
            EnableTodoProvider = false,
        });
        var session = await agent.CreateSessionAsync(ct);
        var prompt = await HumanInputBridge.PrepareQuestionAsync(agent, session, "Уточни формат.",
            text => text.EndsWith('?'), cancellationToken: ct);
        Assert.Equal("Какой формат нужен?", prompt);
        Assert.Equal(2, model.Requests.Count);
        var bridge = new HumanInputBridge(this.directory.FullName);
        await bridge.PauseAsync("format", prompt, ct);
        Assert.Equal("SVG", await bridge.ResumeAsync("format", "SVG", ct));
        Assert.Equal(2, model.Requests.Count);

        model.Script.Enqueue(_ => FakeChatClient.Reply("Без вопроса."));
        model.Script.Enqueue(_ => FakeChatClient.Reply("Опять без вопроса."));
        await Assert.ThrowsAsync<InvalidDataException>(() => HumanInputBridge.PrepareQuestionAsync(
            agent, session, "Уточни размер.", text => text.EndsWith('?'), 2, ct));
        Assert.Equal(4, model.Requests.Count);
    }
}
