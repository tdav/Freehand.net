using System.Collections;
using Freehand.Agents.Host;
using Freehand.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

/// <summary>
/// Модульные тесты координатора агентов <see cref="AgentCoordinator"/>, менеджера контекста
/// <see cref="ContextBudgetManager"/> и сквозной интеграции в <see cref="FreehandRuntime"/>.
/// </summary>
[Collection("FreehandHome")]
public sealed class AgentCoordinatorTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("freehand-coord-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("FREEHAND_HOME", this.previousHome);
        try
        {
            Directory.Delete(this.directory, recursive: true);
        }
        catch
        {
            // Временные файлы на Windows могут освобождаться чуть позже.
        }
    }

    [Fact]
    public async Task LocalEndpoint_SerializesConcurrentRequests_WhileCloudAllowsParallel()
    {
        using var coordinator = new AgentCoordinator(options: new AgentCoordinatorOptions
        {
            MaxConcurrentLocalRequests = 1,
            MaxConcurrentCloudRequests = 3,
        });

        var localProbe = new ConcurrencyProbeChatClient(delayMs: 120);
        var localProfile = new LlmEndpointProfile("local-ai", "OpenAI", "Qwen4-35B", new Uri("http://localhost:48000/v1"), 90_000, 16_000);
        var local1 = coordinator.WrapClient(localProbe, () => localProfile, flowId: "local-1", agentRole: "primary");
        var local2 = coordinator.WrapClient(localProbe, () => localProfile, flowId: "local-2", agentRole: "subagent:coder");

        await Task.WhenAll(
            local1.GetResponseAsync([new ChatMessage(ChatRole.User, "one")], cancellationToken: TestContext.Current.CancellationToken),
            local2.GetResponseAsync([new ChatMessage(ChatRole.User, "two")], cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(1, localProbe.MaxConcurrentObserved);

        var cloudProbe = new ConcurrencyProbeChatClient(delayMs: 140);
        var cloudProfile = new LlmEndpointProfile("anthropic", "Anthropic", "claude-sonnet", BaseUrl: null, 200_000, 16_000);
        var cloud1 = coordinator.WrapClient(cloudProbe, () => cloudProfile, flowId: "cloud-1", agentRole: "primary");
        var cloud2 = coordinator.WrapClient(cloudProbe, () => cloudProfile, flowId: "cloud-2", agentRole: "subagent:researcher");

        await Task.WhenAll(
            cloud1.GetResponseAsync([new ChatMessage(ChatRole.User, "one")], cancellationToken: TestContext.Current.CancellationToken),
            cloud2.GetResponseAsync([new ChatMessage(ChatRole.User, "two")], cancellationToken: TestContext.Current.CancellationToken));

        Assert.True(cloudProbe.MaxConcurrentObserved >= 2, "Облачные запросы должны выполняться параллельно.");
    }

    [Fact]
    public void ContextBudget_SanitizesForeignProtectedDataAndCollapsesOldHarnessNotes()
    {
        var manager = new ContextBudgetManager();
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "[harness] Memory files, loaded at the start of this session.\nGlobal"),
            new(ChatRole.User, "Создай Тетрис"),
            new(ChatRole.Assistant, [
                new TextReasoningContent(string.Empty) { ProtectedData = "ANTHROPIC_ENCRYPTED_SIGNATURE_BLOB" },
                new TextContent("Проверяю Node.js"),
                new FunctionCallContent("toolu_1", "bash", new Dictionary<string, object?> { ["command"] = "node -v" }),
            ]),
            new(ChatRole.Tool, [new FunctionResultContent("toolu_1", "v26.8.1\n[exit 0, 0.2s]")]),
            new(ChatRole.User, "[harness] turn 1 | context 58,853 / 200,000 tokens"),
            new(ChatRole.User, "Продолжай"),
            new(ChatRole.Assistant, "Хорошо"),
            new(ChatRole.User, "[harness] turn 2 | context 41,795 / 90,000 tokens"),
        };

        var prep = manager.PrepareMessages(messages, targetProviderType: "OpenAI", nonMessageTokens: 1_000, effectiveContextLimit: 90_000);

        Assert.True(prep.Modified);
        Assert.Equal(1, prep.StrippedReasoningBlocks);
        Assert.Equal(1, prep.DroppedHarnessNotes);
        Assert.DoesNotContain(prep.Messages, m => m.Text?.Contains("turn 1", StringComparison.Ordinal) == true);
        Assert.Contains(prep.Messages, m => m.Text?.Contains("turn 2", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(
            prep.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>(),
            r => !string.IsNullOrEmpty(r.ProtectedData));
    }

    [Fact]
    public async Task PrefillMemoryExceeded_AdaptsLimit_UnloadsTools_CompactsAndRetriesSuccessfully()
    {
        // Наполняем каталог 12 MCP-инструментами (включает on-demand режим) и активируем 2 из них.
        var mcpTools = Enumerable.Range(1, 12)
            .Select(i => AIFunctionFactory.Create((string q) => q, name: $"firecrawl_tool_{i}", description: new string('D', 200)))
            .ToList();
        var catalog = new DynamicToolCatalog(mcpTools, mcpTools.ToDictionary(t => t.Name, _ => "firecrawl"));
        catalog.Activate(["firecrawl_tool_1", "firecrawl_tool_2"]);
        Assert.Equal(2, catalog.GetSnapshot().ActiveExternalTools);

        using var coordinator = new AgentCoordinator(catalog, new AgentCoordinatorOptions
        {
            MaxOverflowRetries = 2,
            Budget = new ContextBudgetOptions { KeepRecentTurns = 1 },
        });

        var adaptedEvents = new List<CoordinatorContextAdaptedEvent>();
        coordinator.Event += ev =>
        {
            if (ev is CoordinatorContextAdaptedEvent adapted)
            {
                adaptedEvents.Add(adapted);
            }
        };

        var compactedSynced = false;
        var attempts = 0;
        var sentToolCounts = new List<int>();
        var sentMessageCounts = new List<int>();
        var mockInner = new ScriptedRetryChatClient((msgs, opts) =>
        {
            attempts++;
            sentToolCounts.Add(opts?.Tools?.Count ?? 0);
            sentMessageCounts.Add(msgs.Count);
            if (attempts == 1)
            {
                throw new InvalidOperationException(
                    "HTTP 400 (invalid_request_error: prefill_memory_exceeded)\n"
                    + "oMLX prefill memory guard rejected this prompt: Prefill would require ~20.73 GB peak "
                    + "(current 7.06 GB + KV+SDPA 13.67 GB) but the prefill limit is 19.42 GB. "
                    + """{"estimated_bytes":22258113074,"limit_bytes":20857055408}""");
            }

            return FakeChatClient.Reply("Готово после сжатия!", input: 2_500, output: 40);
        });

        var profile = new LlmEndpointProfile("local-ai", "OpenAI", "Jundot/Qwen4-35B-A3B", new Uri("http://localhost:48000/v1"), 90_000, 16_000);
        var wrapped = coordinator.WrapClient(
            mockInner,
            () => profile,
            flowId: "main",
            agentRole: "primary",
            onContextCompacted: (_, _) => compactedSynced = true,
            refreshTools: () => [.. catalog.GetExposedTools()]);

        var history = new List<ChatMessage>
        {
            new(ChatRole.System, "You are a coding agent."),
            new(ChatRole.User, "[harness] Memory files, loaded at the start of this session.\nMemory"),
            new(ChatRole.User, "Первый вопрос " + new string('a', 1_500)),
            new(ChatRole.Assistant, "Первый ответ " + new string('b', 1_500)),
            new(ChatRole.User, "Второй вопрос " + new string('c', 1_500)),
            new(ChatRole.Assistant, "Второй ответ " + new string('d', 1_500)),
            new(ChatRole.User, "Третий вопрос " + new string('e', 1_500)),
            new(ChatRole.Assistant, "Третий ответ " + new string('f', 1_500)),
            new(ChatRole.User, "Текущая задача"),
        };

        var chatOptions = new ChatOptions { Tools = [.. catalog.GetExposedTools()] };
        var response = await wrapped.GetResponseAsync(history, chatOptions, TestContext.Current.CancellationToken);

        Assert.Equal("Готово после сжатия!", response.Text);
        Assert.Equal(2, attempts);
        Assert.True(compactedSynced, "Координатор должен синхронизировать сжатый контекст с агентом.");
        Assert.Equal(0, catalog.GetSnapshot().ActiveExternalTools);
        Assert.True(sentToolCounts[1] < sentToolCounts[0], "При повторе неиспользуемые MCP-инструменты должны быть выгружены.");
        Assert.True(sentMessageCounts[1] < sentMessageCounts[0], "При повторе история должна быть компактифицирована.");
        Assert.NotNull(coordinator.BudgetManager.GetLearnedPrefillLimit(profile.EndpointKey, profile.ModelId));
        Assert.Contains(adaptedEvents, e => e.IsWarning && e.Message.Contains("prefill", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DelegateTask_RunsIsolatedSubagentAndTracksFlowInCoordinator()
    {
        var workdir = Path.Combine(this.directory, "work");
        var sessionDir = Path.Combine(this.directory, "session");
        Directory.CreateDirectory(workdir);
        Directory.CreateDirectory(sessionDir);

        using var coordinator = new AgentCoordinator();
        var subFake = new FakeChatClient();
        subFake.Script.Enqueue(_ => FakeChatClient.Reply("Все 12 тестов Тетриса пройдены.", input: 420, output: 25));

        var profile = new LlmEndpointProfile("local-ai", "OpenAI", "Qwen4-35B", new Uri("http://localhost:48000/v1"), 90_000, 16_000);
        var delegateTool = coordinator.CreateDelegateTool((req, ct) => coordinator.RunSubagentAsync(
            req,
            subFake,
            profile,
            workdir,
            sessionDir,
            shell: null,
            skills: null,
            defaultTimeoutSeconds: 30,
            reasoning: null,
            cancellationToken: ct));

        var result = (await delegateTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["role"] = "tester",
                ["task"] = "Проверь все функции игры Тетрис",
                ["maxTurns"] = 5,
            }),
            TestContext.Current.CancellationToken))?.ToString() ?? string.Empty;

        Assert.Contains("[subagent:tester", result);
        Assert.Contains("Все 12 тестов Тетриса пройдены.", result);

        var flows = coordinator.GetFlows();
        Assert.Single(flows);
        Assert.Equal("subagent:tester", flows[0].AgentRole);
        Assert.Equal(LlmFlowState.Completed, flows[0].State);
        Assert.Equal(420, flows[0].TotalInputTokens);
    }

    [Fact]
    public async Task FreehandRuntime_PopulatesPromptBreakdownInErrorReport_AndSupportsManualCompaction()
    {
        var home = Path.Combine(this.directory, "home");
        var workdir = Path.Combine(this.directory, "work");
        var cfgDir = Path.Combine(this.directory, "cfg");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(workdir);
        Directory.CreateDirectory(cfgDir);
        Environment.SetEnvironmentVariable("FREEHAND_HOME", home);

        File.WriteAllText(Path.Combine(cfgDir, "appsettings.json"), """
            {
              "Freehand": {
                "Provider": "local-ai",
                "Model": "qwen-test",
                "Providers": {
                  "local-ai": {
                    "Type": "OpenAI",
                    "Name": "Local AI",
                    "BaseUrl": "http://localhost:48000/v1",
                    "Models": [
                      { "Id": "qwen-test", "Name": "Qwen Test", "ContextLimit": 90000, "OutputLimit": 16000 }
                    ]
                  }
                },
                "Hooks": { "Enabled": false }
              }
            }
            """);

        var fake = new FakeChatClient();
        fake.Script.Enqueue(_ => FakeChatClient.Reply("Ответ 1", input: 1_200, output: 30));
        fake.Script.Enqueue(_ => FakeChatClient.Reply("Ответ 2", input: 1_600, output: 30));
        fake.Script.Enqueue(_ => FakeChatClient.Reply("Ответ 3", input: 2_000, output: 30));

        await using var runtime = await FreehandRuntime.CreateAsync(
            new FreehandStartupOptions { WorkingDirectory = workdir, NoMcp = true, NoHooks = true },
            cfgDir,
            chatClientFactory: _ => fake,
            environment: new Hashtable(),
            enableVoice: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var events = new List<RuntimeStreamEvent>();
        Assert.True(await runtime.ExecuteTaskAsync("Первая задача", events.Add, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(await runtime.ExecuteTaskAsync("Вторая задача", events.Add, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(await runtime.ExecuteTaskAsync("Третья задача", events.Add, cancellationToken: TestContext.Current.CancellationToken));

        Assert.NotNull(runtime.Coordinator.LastPromptBreakdown);
        Assert.Equal(2_000, runtime.Coordinator.LastPromptBreakdown.ActualInputTokens);

        var errCtx = runtime.BuildErrorContext("TestOp");
        Assert.NotNull(errCtx.Extra);
        Assert.True(errCtx.Extra.ContainsKey("PromptBreakdown"));
        Assert.Contains("qwen-test", errCtx.Extra["PromptBreakdown"]);

        var compactMsg = runtime.CompactCurrentContext();
        Assert.Contains("Контекст оптимизирован", compactMsg);
    }

    private sealed class ConcurrencyProbeChatClient(int delayMs) : IChatClient
    {
        private int active;
        private int maxObserved;

        public int MaxConcurrentObserved => Volatile.Read(ref this.maxObserved);

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref this.active);
            int snapshot;
            while (current > (snapshot = Volatile.Read(ref this.maxObserved)))
            {
                Interlocked.CompareExchange(ref this.maxObserved, current, snapshot);
            }

            try
            {
                await Task.Delay(delayMs, cancellationToken);
                return FakeChatClient.Reply("ok");
            }
            finally
            {
                Interlocked.Decrement(ref this.active);
            }
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class ScriptedRetryChatClient(Func<List<ChatMessage>, ChatOptions?, ChatResponse> handler) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler([.. messages], options));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
