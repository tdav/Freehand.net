using Freehand.Agents.Host;
using Freehand.Core;
using Freehand.OpenAI;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

public sealed class HarnessRoleRunnerTests
{
    [Fact]
    public async Task IsolatedRole_UsesOnlyItsOwnTools_AndReleasesSlotForResearcher()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var model = new FakeChatClient();
        model.Script.Enqueue(_ => FakeChatClient.Call("ask_researcher", "проверить факт"));
        model.Script.Enqueue(_ => FakeChatClient.Reply("подтверждение"));
        model.Script.Enqueue(_ => FakeChatClient.Reply("план"));
        var settings = new FreehandSettings { Coordinator = { MaxConcurrentLocalRequests = 1 } };
        using var runner = new HarnessRoleRunner(settings, Profile, _ => model);
        var ask = AIFunctionFactory.Create((string command, CancellationToken ct) =>
            runner.RunAsync("researcher", "проверь", command, [], null, ct), name: "ask_researcher");
        var plan = await runner.RunAsync("planner", "составь план", "данные планировщика", [ask], null, timeout.Token);

        Assert.Equal("план", plan);
        Assert.Equal(3, model.Requests.Count);
        Assert.Contains("составь план", model.Requests[0].Options?.Instructions);
        Assert.DoesNotContain("составь план", model.Requests[1].Options?.Instructions);
        Assert.Contains("проверь", model.Requests[1].Options?.Instructions);
        Assert.Equal("ask_researcher", Assert.Single(model.Requests[0].Options!.Tools!).Name);
        Assert.Empty(model.Requests[1].Options?.Tools ?? []);
        Assert.DoesNotContain(model.Requests[1].Messages, m => m.Text.Contains("данные планировщика"));
        Assert.Contains(model.Requests[1].Messages, m => m.Text.Contains("проверить факт"));
        var reply = Assert.Single(model.Requests[2].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Contains("подтверждение", reply.Result?.ToString());
        Assert.Contains("researcher", runner.Diagnostic);
        Assert.Contains("planner", runner.Diagnostic);
        Assert.DoesNotContain("данные планировщика", runner.Diagnostic);
    }

    [Fact]
    public async Task ModelChange_RecalculatesOutputReserve_AndRejectsUnsafeInputBeforeSend()
    {
        var ct = TestContext.Current.CancellationToken;
        using var model = new FakeChatClient();
        var current = Profile() with { ContextLimit = null };
        using var runner = new HarnessRoleRunner(new FreehandSettings { Coordinator = { Enabled = false } },
            () => current, _ => model);
        Task<string> Plan(string task) => runner.RunAsync("planner", "инструкции", task, [], null, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Plan("нет окна"));
        current = Profile() with { ContextLimit = 4096, OutputLimit = 4096 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Plan("нет места"));
        current = current with { OutputLimit = 4000 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Plan(new string('a', 3_000)));
        current = Profile() with { PrefillLimit = 256 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Plan(new string('b', 3_000)));
        Assert.Empty(model.Requests);

        current = Profile();
        model.Script.Enqueue(_ => FakeChatClient.Reply("первый"));
        Assert.Equal("первый", await Plan("первое задание"));
        Assert.Equal(2048, model.Requests[0].Options?.MaxOutputTokens);
        current = current with { Connection = current.Connection with { Model = "small" }, ContextLimit = 4096 };
        model.Script.Enqueue(_ => FakeChatClient.Reply("второй"));
        Assert.Equal("второй", await Plan("другое задание"));
        Assert.Equal(1024, model.Requests[1].Options?.MaxOutputTokens);
        Assert.DoesNotContain(model.Requests[1].Messages, m => m.Text.Contains("первое задание"));
        Assert.Contains("small", runner.Diagnostic);
        Assert.Contains("окно 4096", runner.Diagnostic);
        Assert.Contains("100 вход, 10 выход", runner.Diagnostic);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Budget_CompactsHistoryOnce_RetainsAssignmentAndLastPair_WithoutRepeatingTools(bool overflow)
    {
        var ct = TestContext.Current.CancellationToken;
        using var model = new FakeChatClient();
        model.Script.Enqueue(_ => FakeChatClient.Call("read", "first"));
        model.Script.Enqueue(_ => FakeChatClient.Call("read", "last"));
        if (overflow)
        {
            model.Script.Enqueue(_ => throw new InvalidOperationException("context_length_exceeded"));
        }

        model.Script.Enqueue(_ => FakeChatClient.Reply("готово"));
        int calls = 0;
        var read = AIFunctionFactory.Create((string command) =>
        {
            calls++;
            if (command == "first") return new string('a', 4_000);
            return "последний результат" + (overflow ? "" : new string('b', 8_000));
        }, name: "read");
        var settings = new FreehandSettings { Coordinator = { SoftContextThreshold = 0.30, HardContextThreshold = 0.45 } };
        var profile = overflow ? Profile() : Profile() with { ContextLimit = 5_000, OutputLimit = 900 };
        using var runner = new HarnessRoleRunner(settings, () => profile, _ => model);
        const string assignment = "Задача, версия и ссылки на документы.";
        Assert.Equal("готово", await runner.RunAsync("verifier", "проверь", assignment, [read], null, ct));
        Assert.Equal(2, calls);
        Assert.Equal(overflow ? 4 : 3, model.Requests.Count);
        var retried = model.Requests[^1].Messages;
        Assert.Contains(retried, m => m.Role == ChatRole.User && m.Text == assignment);
        var call = Assert.Single(retried.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        var result = Assert.Single(retried.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(call.CallId, result.CallId);
        Assert.Contains("последний результат", result.Result?.ToString());
        Assert.Contains("сжатий 1", runner.Diagnostic);
        Assert.Contains(overflow ? "повторов 1" : "повторов 0", runner.Diagnostic);
    }

    [Fact]
    public async Task QueueCancellation_LeavesSlotOwnedByActiveRequest_AndRecordsZeroCalls()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var queued = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var model = new FakeChatClient();
        model.Script.Enqueue(_ => FakeChatClient.Reply("один"));
        model.Script.Enqueue(_ => FakeChatClient.Reply("два"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = new HarnessRoleRunner(new FreehandSettings(), Profile,
            _ => new PausedClient(model, entered, release));
        var first = runner.RunAsync("planner", "инструкции", "один", [], null, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        var second = runner.RunAsync("coder", "инструкции", "отмена", [], null, queued.Token);
        await queued.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Contains("coder · large · отменён · запросов 0", runner.Diagnostic);
        var third = runner.RunAsync("specifier", "инструкции", "два", [], null, timeout.Token);
        Assert.Contains("specifier · large · в очереди", runner.Diagnostic);
        release.SetResult();
        Assert.Equal("один", await first);
        Assert.Equal("два", await third);
        Assert.Equal(2, model.Requests.Count);
    }

    [Fact]
    public async Task Interviewer_RetriesQuestionWithinOneRoleSession()
    {
        using var model = new FakeChatClient();
        model.Script.Enqueue(_ => FakeChatClient.Reply("без вопроса"));
        model.Script.Enqueue(_ => FakeChatClient.Reply("Какой формат?"));
        using var runner = new HarnessRoleRunner(new FreehandSettings(), Profile, _ => model);
        var result = await runner.RunAsync("interviewer", "сформулируй вопрос", "уточни формат",
            [], text => text.EndsWith('?'), TestContext.Current.CancellationToken);
        Assert.Equal("Какой формат?", result);
        Assert.Equal(2, model.Requests.Count);
        Assert.All(model.Requests, request => Assert.Empty(request.Options?.Tools ?? []));
    }

    private static ModelSelection Profile() => new("local", new OpenAIChatClientProvider(),
        new ChatProviderSettings("test", "large", new Uri("http://localhost:1234/v1")), 16_384, null, true);

    private sealed class PausedClient(IChatClient model, TaskCompletionSource entered, TaskCompletionSource release)
        : DelegatingChatClient(model)
    {
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
    }
}
